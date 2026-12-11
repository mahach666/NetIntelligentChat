using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Mcp;

namespace NetIntelligentChat.Core.Tools
{
    /// <summary>
    /// Готовый набор инструментов приложения из делегатов: хозяин описывает инструменты, а режим «только чтение», карточку
    /// подтверждения записи, ошибки и сообщение об изменении набора набор берёт на себя. Для сложных случаев можно реализовать
    /// <see cref="IMcpToolProvider"/> напрямую (так сделан набор Pilot).
    /// <code>
    /// var tools = new ToolSet(services.Mode, services.Confirmations, services.Log)
    ///     .Read("get_time", "Текущее время", ToolArgs.Schema(new JObject()), (args, ct) => Task.FromResult&lt;object&gt;(DateTime.Now.ToString("s")))
    ///     .Write("add_note", "Добавляет заметку", ToolArgs.Schema(new JObject { ["text"] = ToolArgs.Str("Текст") }, "text"),
    ///            args => new ConfirmationRequest { Title = "добавить заметку", Lines = new[] { (string)args["text"] } },
    ///            (args, ct) => ...);
    /// </code>
    /// </summary>
    public sealed class ToolSet : IMcpToolProvider, IToolCatalog, IToolDescriber
    {
        private static readonly TimeSpan DefaultConfirmTimeout = TimeSpan.FromMinutes(2);

        private sealed class Entry
        {
            public McpToolDefinition Definition;
            public Func<JObject, CancellationToken, Task<object>> Run;
            public Func<JObject, ConfirmationRequest> Confirm;
            public Func<JObject, string> Describe;
        }

        private readonly WriteModeSwitch _mode;
        private readonly IConfirmationService _confirmations;
        private readonly Action<string, object> _log;
        private readonly TimeSpan _confirmTimeout;
        private readonly List<Entry> _entries = new List<Entry>();

        public ToolSet(WriteModeSwitch mode, IConfirmationService confirmations, Action<string, object> log = null, TimeSpan? confirmTimeout = null)
        {
            _mode = mode ?? throw new ArgumentNullException(nameof(mode));
            _confirmations = confirmations ?? throw new ArgumentNullException(nameof(confirmations));
            _log = log;
            _confirmTimeout = confirmTimeout ?? DefaultConfirmTimeout;
            _mode.Changed += (s, e) => ToolsChanged?.Invoke(this, EventArgs.Empty);
        }

        public event EventHandler ToolsChanged;

        /// <summary>Инструмент только для чтения. <paramref name="describe"/>: подпись вызова для окна чата (необязательно).</summary>
        public ToolSet Read(string name, string description, JObject schema, Func<JObject, CancellationToken, Task<object>> run, Func<JObject, string> describe = null)
        {
            _entries.Add(new Entry { Definition = new McpToolDefinition(name, description, schema, true), Run = run, Describe = describe });
            return this;
        }

        /// <summary>
        /// Инструмент записи: скрыт в режиме «только чтение», а в режиме записи выполняется только после подтверждения карточкой.
        /// <paramref name="confirm"/> описывает, что именно предлагается сделать.
        /// </summary>
        public ToolSet Write(string name, string description, JObject schema, Func<JObject, ConfirmationRequest> confirm,
            Func<JObject, CancellationToken, Task<object>> run, Func<JObject, string> describe = null)
        {
            _entries.Add(new Entry { Definition = new McpToolDefinition(name, description, schema, false), Run = run, Confirm = confirm, Describe = describe });
            return this;
        }

        public IReadOnlyList<McpToolDefinition> AllTools => _entries.Select(e => e.Definition).ToList();

        public IReadOnlyList<McpToolDefinition> ListTools() =>
            _entries.Where(e => e.Definition.ReadOnly || _mode.Mode == WriteMode.ReadWrite).Select(e => e.Definition).ToList();

        public string Describe(string toolName, JObject arguments) =>
            _entries.FirstOrDefault(e => e.Definition.Name == toolName)?.Describe?.Invoke(arguments ?? new JObject());

        public async Task<McpToolResult> CallAsync(string name, JObject arguments, CancellationToken cancellation)
        {
            var entry = _entries.FirstOrDefault(e => e.Definition.Name == name);
            if (entry == null)
                return McpToolResult.Error("Неизвестный инструмент: " + name);
            var args = arguments ?? new JObject();
            try
            {
                if (!entry.Definition.ReadOnly)
                {
                    if (_mode.Mode == WriteMode.ReadOnly)
                    {
                        _log?.Invoke("write-refused", new { tool = name, reason = "read-only" });
                        return McpToolResult.Error(WriteModeSwitch.ReadOnlyRefusal);
                    }
                    var decision = await _mode.ConfirmWriteAsync(_confirmations, entry.Confirm(args), _confirmTimeout, cancellation, _log, name).ConfigureAwait(false);
                    if (decision != ConfirmationDecision.Approved)
                    {
                        _log?.Invoke("write-declined", new { tool = name, decision = decision.ToString() });
                        return McpToolResult.Refused("Пользователь не подтвердил действие (" + decision + "). Не повторяй попытку без новой просьбы.");
                    }
                }
                var result = await entry.Run(args, cancellation).ConfigureAwait(false);
                return McpToolResult.Ok(result);
            }
            catch (ToolFailure ex)
            {
                return ex.Declined ? McpToolResult.Refused(ex.Message) : McpToolResult.Error(ex.Message);
            }
        }
    }
}
