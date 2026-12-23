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
    /// A ready-made set of the application's tools built from delegates: the host describes the tools, and the set takes care of Read only mode, the write
    /// confirmation card, errors and the notification about a change of the set. For complex cases you can implement
    /// <see cref="IMcpToolProvider"/> directly (the host's own set does it that way).
    /// <code>
    /// var tools = new ToolSet(services.Mode, services.Confirmations, services.Log)
    ///     .Read("get_time", "Current time", ToolArgs.Schema(new JObject()), (args, ct) => Task.FromResult&lt;object&gt;(DateTime.Now.ToString("s")))
    ///     .Write("add_note", "Adds a note", ToolArgs.Schema(new JObject { ["text"] = ToolArgs.Str("Text") }, "text"),
    ///            args => new ConfirmationRequest { Title = "add a note", Lines = new[] { (string)args["text"] } },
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
            public Func<JObject, CancellationToken, Task<ConfirmationRequest>> Confirm;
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
        }

        public event EventHandler ToolsChanged
        {
            add => _mode.Changed += value;
            remove => _mode.Changed -= value;
        }

        /// <summary>A read-only tool. <paramref name="describe"/>: the call label for the chat window (optional).</summary>
        public ToolSet Read(string name, string description, JObject schema, Func<JObject, CancellationToken, Task<object>> run, Func<JObject, string> describe = null)
        {
            _entries.Add(new Entry { Definition = new McpToolDefinition(name, description, schema, true), Run = run, Describe = describe });
            return this;
        }

        /// <summary>
        /// A write tool: hidden in Read only mode, and in write mode it runs only after confirmation with a card.
        /// <paramref name="confirm"/> describes what exactly is proposed.
        /// </summary>
        public ToolSet Write(string name, string description, JObject schema, Func<JObject, ConfirmationRequest> confirm,
            Func<JObject, CancellationToken, Task<object>> run, Func<JObject, string> describe = null) =>
            WriteAsync(name, description, schema, (args, ct) => Task.FromResult(confirm(args)), run, describe);

        /// <summary>A write tool whose card takes a while to prepare: the wait blocks no thread and can be cancelled.</summary>
        internal ToolSet WriteAsync(string name, string description, JObject schema, Func<JObject, CancellationToken, Task<ConfirmationRequest>> confirm,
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
                return McpToolResult.Error("Unknown tool: " + name);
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
                    var request = await entry.Confirm(args, cancellation).ConfigureAwait(false);
                    var decision = await _mode.ConfirmWriteAsync(_confirmations, request, _confirmTimeout, cancellation, _log, name).ConfigureAwait(false);
                    if (decision != ConfirmationDecision.Approved)
                    {
                        _log?.Invoke("write-declined", new { tool = name, decision = decision.ToString() });
                        return McpToolResult.Refused("The user did not confirm the action (" + decision + "). Do not retry without a new request.");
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
