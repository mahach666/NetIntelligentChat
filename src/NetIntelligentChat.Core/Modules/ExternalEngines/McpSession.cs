using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Rpc;

namespace NetIntelligentChat.Core.Mcp
{
    /// <summary>
    /// Секреты сессий чата. Секрет выдаётся при создании сессии ACP и передаётся мосту через переменную окружения,
    /// мост предъявляет его первой строкой канала. После завершения сессии секрет отзывается.
    /// </summary>
    public sealed class SessionSecrets
    {
        private readonly object _gate = new object();
        private readonly List<byte[]> _issued = new List<byte[]>();

        /// <summary>Новый случайный секрет в шестнадцатеричной записи (32 байта).</summary>
        public string Issue()
        {
            var bytes = new byte[32];
            using (var rng = RandomNumberGenerator.Create())
                rng.GetBytes(bytes);
            lock (_gate)
                _issued.Add(bytes);
            return ToHex(bytes);
        }

        public bool Validate(string presented)
        {
            if (!TryParseHex(presented, out var bytes))
                return false;
            var ok = false;
            lock (_gate)
            {
                // Перебираем все выданные секреты без раннего выхода: время проверки не зависит от того, какой подошёл.
                foreach (var issued in _issued)
                    ok |= FixedTimeEquals(issued, bytes);
            }
            return ok;
        }

        public void Revoke(string secret)
        {
            if (!TryParseHex(secret, out var bytes))
                return;
            lock (_gate)
                _issued.RemoveAll(issued => FixedTimeEquals(issued, bytes));
        }

        public int Count
        {
            get
            {
                lock (_gate)
                    return _issued.Count;
            }
        }

        public static string ToHex(byte[] bytes)
        {
            var sb = new StringBuilder(bytes.Length * 2);
            foreach (var b in bytes)
                sb.Append(b.ToString("x2"));
            return sb.ToString();
        }

        private static bool TryParseHex(string hex, out byte[] bytes)
        {
            bytes = null;
            if (string.IsNullOrEmpty(hex) || hex.Length != 64)
                return false;
            var result = new byte[32];
            for (var i = 0; i < result.Length; i++)
            {
                if (!byte.TryParse(hex.Substring(i * 2, 2), System.Globalization.NumberStyles.AllowHexSpecifier, null, out result[i]))
                    return false;
            }
            bytes = result;
            return true;
        }

        private static bool FixedTimeEquals(byte[] a, byte[] b)
        {
            if (a.Length != b.Length)
                return false;
            var diff = 0;
            for (var i = 0; i < a.Length; i++)
                diff |= a[i] ^ b[i];
            return diff == 0;
        }
    }

    /// <summary>Рукопожатие канала: мост первой строкой присылает {"secret":"..."}, модуль отвечает {"ok":true|false}.</summary>
    public static class PipeHandshake
    {
        private const int MaxHandshakeLength = 512;

        /// <summary>Сторона моста: true, если модуль принял секрет.</summary>
        public static async Task<bool> ClientAsync(TextReader reader, TextWriter writer, string secret)
        {
            writer.Write(JsonConvert.SerializeObject(new { secret }));
            writer.Write('\n');
            writer.Flush();
            var ack = await reader.ReadLineAsync().ConfigureAwait(false);
            if (ack == null)
                return false;
            try
            {
                return (bool?)JObject.Parse(ack)["ok"] == true;
            }
            catch (JsonException)
            {
                return false;
            }
        }

        /// <summary>Сторона модуля: true, если предъявлен действующий секрет. Ответ мосту отправляется внутри.</summary>
        public static async Task<bool> ServerAsync(TextReader reader, TextWriter writer, SessionSecrets secrets, TimeSpan timeout)
        {
            var readTask = reader.ReadLineAsync();
            var finished = await Task.WhenAny(readTask, Task.Delay(timeout)).ConfigureAwait(false);
            string hello = finished == readTask ? await readTask.ConfigureAwait(false) : null;

            var ok = false;
            if (hello != null && hello.Length <= MaxHandshakeLength)
            {
                try
                {
                    ok = secrets.Validate((string)JObject.Parse(hello)["secret"]);
                }
                catch (JsonException)
                {
                    ok = false;
                }
            }
            writer.Write(new JObject { ["ok"] = ok }.ToString(Formatting.None));
            writer.Write('\n');
            writer.Flush();
            return ok;
        }
    }

    /// <summary>Одна сессия моста на стороне модуля: рукопожатие, затем MCP по строкам JSON.</summary>
    public static class McpSession
    {
        /// <param name="log">Журнал: вид события и данные.</param>
        public static async Task RunAsync(TextReader reader, TextWriter writer, McpServer server, IMcpToolProvider tools,
            SessionSecrets secrets, Action<string, object> log, CancellationToken stop)
        {
            if (!await PipeHandshake.ServerAsync(reader, writer, secrets, TimeSpan.FromSeconds(5)).ConfigureAwait(false))
            {
                log?.Invoke("session-rejected", null);
                return;
            }
            log?.Invoke("session-open", null);

            using (var cancellation = CancellationTokenSource.CreateLinkedTokenSource(stop))
            using (var peer = new JsonRpcPeer(reader, writer))
            {
                var initialized = 0;
                EventHandler changed = (s, e) =>
                {
                    if (Volatile.Read(ref initialized) == 0)
                        return;
                    try
                    {
                        peer.SendNotification("notifications/tools/list_changed");
                    }
                    catch (PeerClosedException)
                    {
                        // Мост уже отключился.
                    }
                };
                peer.OnRequest = async (method, parameters) =>
                {
                    var result = await server.HandleRequestAsync(method, parameters, cancellation.Token).ConfigureAwait(false);
                    if (method == "initialize")
                        Volatile.Write(ref initialized, 1);
                    return result;
                };
                peer.OnNoise = line => log?.Invoke("session-noise", line);
                tools.ToolsChanged += changed;
                try
                {
                    peer.Start();
                    await peer.Completion.ConfigureAwait(false);
                }
                finally
                {
                    tools.ToolsChanged -= changed;
                    cancellation.Cancel();
                    log?.Invoke("session-closed", null);
                }
            }
        }
    }
}
