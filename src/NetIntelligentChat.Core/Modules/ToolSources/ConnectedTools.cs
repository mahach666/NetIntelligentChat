using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.Extensibility;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Localization;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Settings;
using NetIntelligentChat.Core.Tools;

namespace NetIntelligentChat.Core.Modules
{
    /// <summary>
    /// The tools of all connected modules (<see cref="IChatToolSource"/>) the user switched on, as one provider that lives as long as the chat.
    /// <see cref="Refresh"/> asks the modules, everything else works with their last answer. The permission is checked on every call: a module that was switched off,
    /// or whose identifier now belongs to another assembly, loses its tools at once.
    /// </summary>
    public sealed class ConnectedTools : IMcpToolProvider, IToolCatalog, IToolDescriber
    {
        private const int MaxPromptDescription = 300;

        private sealed class Connected
        {
            public ChatToolSourceEntry Entry;
            public SourceTools Tools;
            public string Failure;
        }

        private readonly ChatToolSourceRegistry _registry;
        private readonly Func<ChatSettings> _settings;
        private readonly WriteModeSwitch _mode;
        private readonly IConfirmationService _confirmations;
        private readonly Action<string, object> _log;
        private readonly IHostCallExecutor _executor;
        private readonly TimeSpan? _callTimeout;
        private readonly object _refreshing = new object();
        private volatile IReadOnlyList<ChatToolSourceEntry> _entries = new ChatToolSourceEntry[0];
        private volatile IReadOnlyList<Connected> _modules = new Connected[0];
        private event EventHandler SetChanged;

        /// <param name="settings">The current settings: read on every call.</param>
        /// <param name="executor">Runs <see cref="HostCalls"/> of the modules; null: the application does not offer them.</param>
        public ConnectedTools(ChatToolSourceRegistry registry, Func<ChatSettings> settings, WriteModeSwitch mode, IConfirmationService confirmations,
            Action<string, object> log = null, IHostCallExecutor executor = null, TimeSpan? callTimeout = null)
        {
            _registry = registry ?? throw new ArgumentNullException(nameof(registry));
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _mode = mode ?? throw new ArgumentNullException(nameof(mode));
            _confirmations = confirmations ?? throw new ArgumentNullException(nameof(confirmations));
            _log = log;
            _executor = executor;
            _callTimeout = callTimeout;
        }

        public event EventHandler ToolsChanged
        {
            add
            {
                _mode.Changed += value;
                SetChanged += value;
            }
            remove
            {
                _mode.Changed -= value;
                SetChanged -= value;
            }
        }

        /// <summary>All sources found by the last <see cref="Refresh"/>, also those that are switched off or do not work.</summary>
        public IReadOnlyList<ChatToolSourceEntry> Entries => _entries;

        /// <summary>
        /// Finds the modules and asks those that are switched on for their tools. Not for the UI thread: a module that hangs is waited for
        /// (<see cref="SharedToolSources.SetupTimeout"/>).
        /// </summary>
        public void Refresh()
        {
            bool changed;
            lock (_refreshing)
            {
                var settings = _settings();
                var entries = _registry.Entries;
                var modules = Task.WhenAll(entries.Where(e => settings.IsToolSourceEnabled(e.Id, e.Publisher)).Select(e => Task.Run(() => Connect(e)))).GetAwaiter().GetResult();
                changed = _modules.Count > 0 || modules.Length > 0;
                _entries = entries;
                _modules = modules;
            }
            if (changed)
                SetChanged?.Invoke(this, EventArgs.Empty);
        }

        private Connected Connect(ChatToolSourceEntry entry)
        {
            var result = new Connected { Entry = entry, Failure = entry.Failure };
            if (entry.Source != null)
            {
                try
                {
                    result.Tools = SourceTools.Create(entry.Source, _mode, _confirmations, _log, _callTimeout, _executor);
                    _log?.Invoke("tool-source", new { source = entry.Id, publisher = entry.Publisher, tools = result.Tools.AllTools.Count });
                    return result;
                }
                catch (Exception ex)
                {
                    result.Failure = string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message;
                }
            }
            _log?.Invoke("tool-source-failed", new { source = entry.Id, publisher = entry.Publisher, message = result.Failure });
            return result;
        }

        private IEnumerable<Connected> Allowed()
        {
            var settings = _settings();
            return _modules.Where(m => settings.IsToolSourceEnabled(m.Entry.Id, m.Entry.Publisher));
        }

        private IEnumerable<Connected> Working() => Allowed().Where(m => m.Tools != null);

        public IReadOnlyList<McpToolDefinition> AllTools => Working().SelectMany(m => m.Tools.AllTools).ToList();

        public IReadOnlyList<McpToolDefinition> ListTools() => Working().SelectMany(m => m.Tools.ListTools()).ToList();

        private SourceTools Find(string tool) => Working().Select(m => m.Tools).FirstOrDefault(t => t.AllTools.Any(d => d.Name == tool));

        public string Describe(string toolName, JObject arguments) => Find(toolName)?.Describe(toolName, arguments);

        public Task<McpToolResult> CallAsync(string name, JObject arguments, CancellationToken cancellation) =>
            Find(name)?.CallAsync(name, arguments, cancellation)
            ?? Task.FromResult(McpToolResult.Error("Unknown tool: " + name + ". The module it belongs to may have been switched off."));

        /// <summary>One line per working module for the system prompt (<see cref="PromptCapabilities.ToolSources"/>).</summary>
        public IReadOnlyList<string> PromptLines() => Working().Where(m => m.Tools.AllTools.Count > 0)
            .Select(m => "“" + m.Entry.Title + "” (tools with the prefix " + m.Entry.Id + "_)" + About(m.Entry.Description)).ToList();

        private static string About(string description)
        {
            var text = (description ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
            return text.Length == 0 ? "" : ": " + SourceTools.Clip(text, MaxPromptDescription);
        }

        /// <summary>Tells the user in the chat which modules are switched on but do not work, and why.</summary>
        public void Report(IChatSink sink)
        {
            if (sink == null)
                return;
            foreach (var module in Allowed().Where(m => m.Tools == null))
                sink.Notice(Loc.F("Module “{0}” is not connected: {1}", module.Entry.Title, module.Failure));
        }
    }
}
