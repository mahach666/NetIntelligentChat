using NetIntelligentChat.Core.Rpc;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Settings;
using NetIntelligentChat.Core.Tools;
using NetIntelligentChat.Core.Localization;

namespace NetIntelligentChat.Core.Extensions
{
    /// <summary>
    /// Расширения агента: инструменты внешних серверов MCP (по сети или локальные программы). Серверы подключаются при старте чата;
    /// недоступный сервер не мешает остальным, о нём приходит заметка. Вызовы подтверждаются по настройке сервера.
    /// Имена инструментов получают префикс сервера (rag_search), чтобы не пересекаться с Pilot и друг с другом.
    /// </summary>
    public sealed class McpExtensions : IToolSession, IToolDescriber
    {
        private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(8);

        /// <summary>Локальной программе (например npx) на первый запуск нужно больше времени: она может скачивать пакет.</summary>
        private static readonly TimeSpan LocalConnectTimeout = TimeSpan.FromSeconds(40);
        private static readonly TimeSpan CallTimeout = TimeSpan.FromMinutes(3);
        private static readonly TimeSpan ConfirmTimeout = TimeSpan.FromMinutes(2);
        private static readonly Regex NameChars = new Regex("[^A-Za-z0-9_-]+", RegexOptions.Compiled);

        private sealed class Entry
        {
            public McpServerSetting Server;
            public string Prefix;
            public McpClient Client;
            public McpRemoteTool Remote;
            public McpToolDefinition Definition;
        }

        private readonly IReadOnlyList<McpServerSetting> _servers;
        private readonly bool _allowLocal;
        private readonly Func<McpServerSetting, IMcpTransport> _transports;
        private readonly IConfirmationService _confirmations;
        private readonly Action<string> _notice;
        private readonly Action<string, object> _log;
        private readonly object _gate = new object();
        private readonly List<Entry> _entries = new List<Entry>();
        private readonly List<McpClient> _clients = new List<McpClient>();
        private bool _initialized;

        public McpExtensions(IEnumerable<McpServerSetting> servers, bool allowLocalServers, Func<McpServerSetting, IMcpTransport> transports,
            IConfirmationService confirmations, Action<string> notice = null, Action<string, object> log = null)
        {
            _servers = (servers ?? Enumerable.Empty<McpServerSetting>()).Where(s => s != null && s.Enabled).ToList();
            _allowLocal = allowLocalServers;
            _transports = transports ?? throw new ArgumentNullException(nameof(transports));
            _confirmations = confirmations ?? throw new ArgumentNullException(nameof(confirmations));
            _notice = notice;
            _log = log;
        }

        public event EventHandler ToolsChanged;

        public bool HasServers => _servers.Count > 0;

        public async Task InitializeAsync(CancellationToken cancellation)
        {
            lock (_gate)
            {
                if (_initialized)
                    return;
                _initialized = true;
            }
            var prefixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var jobs = _servers.Select(server => ConnectAsync(server, UniquePrefix(server, prefixes), cancellation)).ToList();
            await Task.WhenAll(jobs).ConfigureAwait(false);
            ToolsChanged?.Invoke(this, EventArgs.Empty);
        }

        private async Task ConnectAsync(McpServerSetting server, string prefix, CancellationToken cancellation)
        {
            var label = string.IsNullOrWhiteSpace(server.Name) ? prefix : server.Name;
            if (string.IsNullOrWhiteSpace(server.Url) && !_allowLocal)
            {
                _notice?.Invoke(Loc.F("Расширение «{0}» пропущено: это локальная программа, а запуск локальных серверов выключен в настройках чата.", label));
                return;
            }

            McpClient client = null;
            var timeout = string.IsNullOrWhiteSpace(server.Url) ? LocalConnectTimeout : ConnectTimeout;
            try
            {
                var transport = _transports(server);
                client = new McpClient(transport, prefix);
                using (var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
                {
                    limit.CancelAfter(timeout);
                    await client.InitializeAsync(limit.Token).ConfigureAwait(false);
                    var tools = await client.ListToolsAsync(limit.Token).ConfigureAwait(false);
                    lock (_gate)
                    {
                        _clients.Add(client);
                        foreach (var remote in tools)
                            _entries.Add(NewEntry(server, prefix, client, remote));
                    }
                    _log?.Invoke("mcp-connected", new { server = label, tools = tools.Count });
                }
            }
            catch (Exception ex) when (!(ex is OperationCanceledException) || !cancellation.IsCancellationRequested)
            {
                var detail = ex is OperationCanceledException ? Loc.F("не ответил за {0} с", (int)timeout.TotalSeconds) : ex.Message;
                var stderr = client?.Diagnostics();
                client?.Dispose();
                _log?.Invoke("mcp-failed", new { server = label, detail });
                _notice?.Invoke(Loc.F("Расширение «{0}» не подключилось: {1}", label, detail) + (string.IsNullOrWhiteSpace(stderr) ? "" : "\n" + LastLines(stderr, 3)));
            }
        }

        private Entry NewEntry(McpServerSetting server, string prefix, McpClient client, McpRemoteTool remote)
        {
            var exposed = Sanitize(prefix + "_" + remote.Name);
            var unique = exposed;
            for (var i = 2; _entries.Any(e => e.Definition.Name == unique); i++)
                unique = exposed.Substring(0, Math.Min(exposed.Length, 60)) + "_" + i;

            var description = (string.IsNullOrWhiteSpace(remote.Description) ? remote.Name : remote.Description) + " [расширение: " + (string.IsNullOrWhiteSpace(server.Name) ? prefix : server.Name) + "]";
            // ReadOnly=true здесь значит «не прятать в режиме только чтение»: расширения подтверждаются своими правилами, а не режимом записи в Pilot.
            return new Entry
            {
                Server = server,
                Prefix = prefix,
                Client = client,
                Remote = remote,
                Definition = new McpToolDefinition(unique, description, remote.InputSchema, true),
            };
        }

        public IReadOnlyList<McpToolDefinition> ListTools()
        {
            lock (_gate)
                return _entries.Select(e => e.Definition).ToList();
        }

        public string Describe(string toolName, JObject arguments)
        {
            var entry = Find(toolName);
            return entry == null ? null : Loc.F("Расширение {0}: {1}", string.IsNullOrWhiteSpace(entry.Server.Name) ? entry.Prefix : entry.Server.Name, entry.Remote.Name);
        }

        public async Task<McpToolResult> CallAsync(string name, JObject arguments, CancellationToken cancellation)
        {
            var entry = Find(name);
            if (entry == null)
                return McpToolResult.Error("Неизвестный инструмент: " + name);

            if (NeedsConfirmation(entry))
            {
                var lines = new List<string>
                {
                    Loc.F("Сервер: {0}", string.IsNullOrWhiteSpace(entry.Server.Name) ? entry.Prefix : entry.Server.Name) + (string.IsNullOrWhiteSpace(entry.Server.Url) ? Loc.T(" (локальная программа)") : " (" + HostOf(entry.Server.Url) + ")"),
                    Loc.F("Инструмент: {0}", entry.Remote.Name),
                };
                if (!string.IsNullOrWhiteSpace(entry.Remote.Description))
                    lines.Add(Truncate(entry.Remote.Description.Trim().Replace("\n", " "), 200));
                lines.Add(Loc.F("Аргументы: {0}", Truncate((arguments ?? new JObject()).ToString(Formatting.None), 600)));
                var decision = await _confirmations.RequestAsync(new ConfirmationRequest { Title = Loc.T("Вызвать инструмент расширения"), Lines = lines.ToArray() }, ConfirmTimeout, cancellation).ConfigureAwait(false);
                _log?.Invoke("confirmation", new { tool = name, decision = decision.ToString() });
                if (decision == ConfirmationDecision.Rejected)
                    return McpToolResult.Refused("Пользователь отклонил вызов инструмента расширения. Не повторяй без новой просьбы.");
                if (decision != ConfirmationDecision.Approved)
                    return McpToolResult.Refused("Вызов инструмента расширения не подтверждён.");
            }

            try
            {
                using (var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
                {
                    limit.CancelAfter(CallTimeout);
                    return await entry.Client.CallToolAsync(entry.Remote.Name, arguments, limit.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            {
                return McpToolResult.Error("Сервер расширения не ответил за " + (int)CallTimeout.TotalSeconds + " с.");
            }
            catch (Exception ex) when (ex is Rpc.JsonRpcException || ex is Rpc.PeerClosedException || ex is IOException)
            {
                _log?.Invoke("mcp-call-failed", new { name, ex.Message });
                return McpToolResult.Error("Ошибка расширения: " + ex.Message);
            }
        }

        private static bool NeedsConfirmation(Entry entry)
        {
            switch (entry.Server.Confirm)
            {
                case McpConfirm.Never: return false;
                case McpConfirm.ReadOnlyAuto: return !entry.Remote.ReadOnlyHint;
                default: return true;
            }
        }

        private Entry Find(string name)
        {
            lock (_gate)
                return _entries.FirstOrDefault(e => e.Definition.Name == name);
        }

        public void Dispose()
        {
            List<McpClient> clients;
            lock (_gate)
            {
                clients = _clients.ToList();
                _clients.Clear();
                _entries.Clear();
            }
            foreach (var client in clients)
            {
                try
                {
                    client.Dispose();
                }
                catch (Exception)
                {
                    // Сервер уже закрыт.
                }
            }
        }

        // ---- имена ----

        private static string UniquePrefix(McpServerSetting server, HashSet<string> used)
        {
            var baseName = NameChars.Replace(server.Name ?? "", "_").Trim('_', '-');
            if (baseName.Length == 0)
                baseName = "mcp";
            if (baseName.Length > 24)
                baseName = baseName.Substring(0, 24);
            var name = baseName;
            for (var i = 2; !used.Add(name); i++)
                name = baseName + i;
            return name;
        }

        /// <summary>Допустимое для моделей имя функции: латиница, цифры, «_» и «-», не длиннее 64 знаков.</summary>
        public static string Sanitize(string name)
        {
            var clean = NameChars.Replace(name ?? "", "_");
            return clean.Length <= 64 ? clean : clean.Substring(0, 64);
        }

        private static string HostOf(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : url;
        private static string Truncate(string text, int limit) => text.Length <= limit ? text : text.Substring(0, limit) + "…";
        private static string LastLines(string text, int count) => string.Join("\n", text.Replace("\r", "").Split('\n').Where(l => l.Length > 0).Reverse().Take(count).Reverse());

        // ---- фабрика каналов по умолчанию ----

        /// <summary>Создаёт канал по настройкам сервера: HTTP, если задан адрес, иначе локальный процесс.</summary>
        public static Func<McpServerSetting, IMcpTransport> DefaultTransports(Func<HttpClient> http, string workingDirectory, string pathVariable)
        {
            return server =>
            {
                if (!string.IsNullOrWhiteSpace(server.Url))
                {
                    if (!Uri.TryCreate(server.Url.Trim(), UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                        throw new InvalidOperationException("Адрес сервера MCP некорректен: " + server.Url);
                    return new HttpMcpTransport(http(), uri, server.Headers);
                }

                var command = ResolveCommand(server.Command, pathVariable);
                if (command == null)
                    throw new InvalidOperationException("Программа сервера не найдена: " + server.Command);
                return new StdioMcpTransport(new EngineLaunch
                {
                    DisplayName = server.Name,
                    FileName = command,
                    Arguments = ArgumentQuoting.Split(server.Arguments ?? ""),
                    WorkingDirectory = workingDirectory,
                    Environment = (server.Environment ?? new List<EnvVarSetting>()).Where(e => !string.IsNullOrWhiteSpace(e.Name) && !e.Name.StartsWith("PILOT_", StringComparison.OrdinalIgnoreCase))
                        .GroupBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Last().Value),
                });
            };
        }

        /// <summary>Находит программу: полный путь как есть, иначе поиск в PATH с расширениями .exe, .cmd, .bat (npx на Windows это npx.cmd).</summary>
        public static string ResolveCommand(string command, string pathVariable)
        {
            if (string.IsNullOrWhiteSpace(command))
                return null;
            var text = command.Trim().Trim('"');
            if (Path.IsPathRooted(text))
                return File.Exists(text) ? text : null;

            var extensions = new[] { "", ".exe", ".cmd", ".bat" };
            foreach (var directory in (pathVariable ?? "").Split(Path.PathSeparator).Select(d => d.Trim().Trim('"')).Where(d => d.Length > 0))
            {
                foreach (var extension in extensions)
                {
                    try
                    {
                        var candidate = Path.Combine(directory, text + extension);
                        if (File.Exists(candidate))
                            return candidate;
                    }
                    catch (ArgumentException)
                    {
                        break;
                    }
                }
            }
            return null;
        }
    }
}
