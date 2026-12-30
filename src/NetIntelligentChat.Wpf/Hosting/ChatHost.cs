using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using NetIntelligentChat.Core.Agent;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.Extensions;
using NetIntelligentChat.Core.History;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Localization;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Settings;
using NetIntelligentChat.Core.Tools;

namespace NetIntelligentChat.Wpf.Hosting
{
    /// <summary>
    /// The chat host inside the application: assembles the settings, the log, the history, the application's tools and the modules, opens the chat tab
    /// and creates the agent. Created through <see cref="ChatHostBuilder"/>. Knows nothing about a particular application: everything specific is
    /// passed in by the profile, the tool factory, the context and the surface.
    /// </summary>
    public sealed class ChatHost : IConfirmationService, IAccessMemory, IDisposable
    {
        private readonly IChatSurface _surface;
        private readonly List<IChatModule> _modules;
        private readonly CodeModeOptions _codeMode;
        private readonly ExternalMcpHost _externalMcp;
        private readonly object _gate = new object();
        private readonly Func<string> _hostLanguage;
        private readonly FileAccessBroker _fileAccess;
        private readonly NetIntelligentChat.Core.Modules.ToolSourcesModule _toolSources;
        private readonly NetIntelligentChat.Core.Modules.ConnectedTools _connected;
        private readonly IMcpToolProvider _engineTools;
        private volatile bool _toolSourcesFresh;
        private HttpClient _http;
        private HttpClient _httpNoRedirect;
        private IChatHistory _history;
        private ChatView _view;
        private bool _stopped;

        /// <summary>
        /// Assembles the host. The external MCP endpoint (when the module is plugged in and the saved setting is enabled) is not started here:
        /// <see cref="ChatHostBuilder.Build"/> calls <see cref="StartExternalMcp"/> after the constructor has finished. A host created some
        /// other way has to call <see cref="StartExternalMcp"/> itself; calling it twice is harmless.
        /// </summary>
        internal ChatHost(ChatHostBuilder builder)
        {
            Profile = builder.Profile;
            if (builder.UpdateCheck != null) Updates = new ChatUpdateSession(builder.UpdateCheck);
            Ui = builder.Ui;
            Context = builder.ContextValue;
            _surface = builder.SurfaceValue;
            SettingsOwnerHandle = builder.SettingsOwnerHandle;
            _modules = builder.Modules.ToList();
            _codeMode = builder.CodeMode;
            Protector = builder.ProtectorValue ?? new DpapiProtector(Profile.ProductId + ".settings.v1");
            UiIds.Prefix = Profile.AutomationPrefix;
            ChatTheme.HostPrefersDark = builder.HostThemeValue;
            _hostLanguage = builder.HostLanguageValue;

            Paths = ChatPaths.ForLocalAppData(builder.LocalAppDataValue, Profile.ProductId);
            Paths.EnsureCreated();
#if NIC_ENGINES
            // The user's engines.json adds CLI engines; their names are needed from the first screen on.
            NetIntelligentChat.Core.Acp.CliCatalog.Reload(Paths);
#endif
            Redactor = new SecretRedactor();
            Log = new FileLog(Paths.Logs, Redactor);
            Store = new ChatSettingsStore(Paths.SettingsFile, Protector, builder.DefaultsValue);
            Settings = Store.Load();
            ApplyLanguage();

            RenewEngineUpdates(null);

            Mode = new WriteModeSwitch(Settings.DefaultWriteMode);
            _fileAccess = new FileAccessBroker(() => Settings.Files, Paths.Protected, this, this, Log.Write);
            Tools = builder.ToolsFactory(new ChatHostServices
            {
                Confirmations = this,
                Mode = Mode,
                Log = Log.Write,
                Ui = Ui,
                Paths = Paths,
                Profile = Profile,
                IsToolGroupEnabled = id => Settings.IsToolGroupEnabled(Profile, id),
                FilePolicy = _fileAccess.CurrentPolicy,
            });

            _engineTools = Tools;
            _toolSources = _modules.OfType<NetIntelligentChat.Core.Modules.ToolSourcesModule>().FirstOrDefault();
            if (_toolSources != null)
            {
                _connected = new NetIntelligentChat.Core.Modules.ConnectedTools(_toolSources.Registry, () => Settings, Mode, this, Log.Write,
                    builder.ModuleCallExecutor, builder.ModuleCallTimeout);
                _engineTools = builder.EngineToolsFactory?.Invoke(Tools, _connected) ?? new CompositeToolProvider(new[] { Tools, _connected });
            }

            Ui.ShutdownStarted += (s, e) => Dispose();
            Log.Write("host-started", new
            {
                Profile.Version,
                product = Profile.ProductId,
                context = Context.Name,
                engine = Settings.EngineId,
                allowed = Settings.IsDatabaseAllowed(Context.Name),
                modules = _modules.Select(m => m.Id).ToArray(),
            });
            if (HasModule(ModuleIds.ExternalMcp))
            {
                try
                {
                    _externalMcp = new ExternalMcpHost(Tools, Profile.ToolServerName, Profile.Version,
                        "Tools of the application the chat is embedded in. Read-only tools read its data; write tools change it and are confirmed by the user in the chat window, following the access mode of the chat.",
                        Log.Write);
                }
                catch (Exception ex)
                {
                    // An MCP endpoint that cannot be prepared must not prevent the chat from opening.
                    Log.Write("external-mcp-start-failed", new { error = ex.Message });
                }
            }
        }

        /// <summary>Starts the external MCP endpoint from the saved setting once the host is fully built (called by <see cref="ChatHostBuilder.Build"/>).</summary>
        internal void StartExternalMcp()
        {
            try
            {
                _externalMcp?.Apply(Settings.ExternalMcp);
            }
            catch (Exception ex)
            {
                Log.Write("external-mcp-start-failed", new { error = ex.Message });
            }
        }

        internal ChatUpdateSession Updates { get; }

        /// <summary>The program of the selected external engine; null: the built-in agent works, or the engines module cannot check programs.</summary>
        internal ChatUpdateSession EngineUpdates { get; private set; }
        internal IntPtr SettingsOwnerHandle { get; }
        public ChatProfile Profile { get; }
        public Dispatcher Ui { get; }

        /// <summary>The document or database the application works in now, see <see cref="SetContext"/>.</summary>
        public ChatContext Context { get; private set; }
        public ChatPaths Paths { get; }
        public ISecretProtector Protector { get; }
        public ChatSettingsStore Store { get; }
        public SecretRedactor Redactor { get; }
        public FileLog Log { get; }
        public ChatSettings Settings { get; private set; }
        public WriteModeSwitch Mode { get; }

        /// <summary>The application's tools: always first in the agent's set.</summary>
        public IMcpToolProvider Tools { get; }

        /// <summary>The endpoint of the chat's MCP server for external agents (http://127.0.0.1:port/mcp); null when it is off or could not start.</summary>
        public string ExternalMcpEndpoint => _externalMcp?.Endpoint;

        /// <summary>Why the external MCP server could not start; null when there is no error (or the server is off).</summary>
        public string ExternalMcpError => _externalMcp?.Error;

        public string Title => Profile.Title;

        /// <summary>The settings window is open next to the host application (see <see cref="ChatHostBuilder.SettingsOwner"/>). Read on the UI thread.</summary>
        public bool SettingsOpen => _view?.SettingsOpen == true;

        public event EventHandler SettingsChanged;

        /// <summary><see cref="Context"/> changed; the conversation goes on.</summary>
        public event EventHandler ContextChanged;

        /// <summary>
        /// The application switched to another document or database. The conversation, the running agent and an open settings window stay as they are, so the host
        /// does not have to be created anew. The application's tools have to make sure themselves which document they work on. Call on the UI thread.
        /// </summary>
        public void SetContext(ChatContext context)
        {
            context = context ?? ChatContext.None;
            if (context.Name == Context.Name && context.Details == Context.Details)
                return;
            Context = context;
            Log.Write("context-changed", new { context = context.Name, allowed = ContextAllowed });
            ContextChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// What the agent may open changed without a settings dialog: the user pressed “Always allow” on a card. The saved settings already hold it, the
        /// conversation goes on; the window refreshes its access button.
        /// </summary>
        public event EventHandler AccessChanged;

        /// <summary>Forgets the folders allowed “for this chat”: a new or another chat starts with the saved settings alone.</summary>
        public void ForgetChatAccess() => _fileAccess.ForgetChatGrants();

        void IAccessMemory.RememberFolder(FolderGrant grant)
        {
            lock (_gate)
            {
                var updated = Settings.Clone();
                updated.Files.Enabled = true;
                var path = FolderPolicy.Normalized(grant.Path);
                var existing = updated.Files.Folders.FirstOrDefault(f => !string.IsNullOrWhiteSpace(f.Path) && string.Equals(FolderPolicy.Normalized(f.Path), path, StringComparison.OrdinalIgnoreCase));
                if (existing == null)
                    updated.Files.Folders.Add(new FolderGrant { Path = path, Write = grant.Write });
                else if (grant.Write)
                    existing.Write = true;
                Store.Save(updated);
                Settings = updated;
            }
            Log.Write("access-remembered", new { kind = "folder", path = grant.Path, grant.Write });
            AccessChanged?.Invoke(this, EventArgs.Empty);
        }

        void IAccessMemory.RememberWebHost(string host)
        {
            if (string.IsNullOrWhiteSpace(host))
                return;
            lock (_gate)
            {
                var updated = Settings.Clone();
                var hosts = (updated.Web.AllowedHosts ?? "").Split(new[] { ',', ';', '\n', '\r', ' ' }, StringSplitOptions.RemoveEmptyEntries).ToList();
                if (!hosts.Any(h => string.Equals(h, host.Trim(), StringComparison.OrdinalIgnoreCase)))
                    hosts.Add(host.Trim().ToLowerInvariant());
                updated.Web.AllowedHosts = string.Join("\n", hosts);
                Store.Save(updated);
                Settings = updated;
            }
            Log.Write("access-remembered", new { kind = "host", host });
            AccessChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>The reasoning effort choice changed without changing the other settings (by the button in the chat window or because the provider rejected it).</summary>
        public event EventHandler EffortChanged;

        /// <summary>The "No confirmations" item is allowed by both the host and the user.</summary>
        public bool UnattendedWritesAvailable => Profile.OfferUnattendedWrites && Settings.AllowUnattendedWrites;

        /// <summary>
        /// Selects the interface language: the user's explicit choice, otherwise the host's language (the host client), otherwise the Windows language. Call on the UI thread:
        /// the host's and the Windows language are read from the UI thread.
        /// </summary>
        public void ApplyLanguage()
        {
            string host = null;
            try
            {
                host = _hostLanguage?.Invoke();
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is NullReferenceException || ex is TypeLoadException || ex is IOException)
            {
                Log?.Write("host-language-failed", new { ex.Message });
            }
            var system = Loc.SystemLanguage();
            var code = LanguageCodes.Resolve(Settings.Language, host, system);
            Loc.Use(code);
            Log?.Write("language", new { setting = Settings.Language, host, system, used = code });
        }

        /// <summary>Whether the module with this identifier is plugged in (<see cref="ModuleIds"/>). The sections of the settings window depend on it.</summary>
        public bool HasModule(string id) => _modules.Any(m => m.Id == id);

        /// <summary>Agent programs installed on this computer that can answer right away (identifier and name). Empty without the engines module.</summary>
        internal Task<IReadOnlyList<KeyValuePair<string, string>>> FindInstalledEnginesAsync()
        {
            var settings = Settings;
            return Task.Run(() =>
            {
                try
                {
                    return (IReadOnlyList<KeyValuePair<string, string>>)_modules.OfType<IInstalledEngines>()
                        .SelectMany(m => m.FindInstalled(settings, Paths, Profile)).ToArray();
                }
                catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException)
                {
                    Log.Write("engines-look-failed", new { error = ex.Message });
                    return new KeyValuePair<string, string>[0];
                }
            });
        }

        private IEngineCatalog CatalogOf(string engineId) =>
            _modules.OfType<IEngineModule>().FirstOrDefault(m => m.Handles(engineId)) as IEngineCatalog;

        /// <summary>What is known about an external engine while it does not run.</summary>
        internal EngineState KnownEngine(string engineId) => CatalogOf(engineId)?.Known(engineId, Paths) ?? EngineState.Empty;

        /// <summary>An offer belongs to one program: another engine or another path starts from the beginning.</summary>
        private void RenewEngineUpdates(ChatSettings previous)
        {
            if (previous != null && previous.EngineId == Settings.EngineId && previous.ExecutablePath == Settings.ExecutablePath)
                return;
            EngineUpdates?.Dispose();
            EngineUpdates = null;
            if (Settings.EngineId == EngineIds.BuiltIn || !(CatalogOf(Settings.EngineId) is IEngineCatalog catalog))
                return;
            EngineUpdates = new ChatUpdateSession(async (manual, cancellation) =>
            {
                var context = new EngineUpdateContext { Settings = Settings.Clone(), Paths = Paths, Profile = Profile, Http = CreateHttpClient, Log = Log.Write };
                var update = await Task.Run(() => catalog.CheckUpdateAsync(context, cancellation), cancellation);
                return update ?? new ChatUpdate(Loc.T("The chat cannot check this engine for updates."));
            });
        }

        /// <summary>The chat window has to end the running engine; it adds what to wait for.</summary>
        internal event Action<ICollection<Task>> EngineReleasing;

        /// <summary>Ends the running engine, so that its program can be replaced.</summary>
        internal Task ReleaseEngineAsync()
        {
            var closing = new List<Task>();
            EngineReleasing?.Invoke(closing);
            return Task.WhenAll(closing);
        }

        /// <summary>The application's plugged-in modules (tool sources) that have registered by now. Empty if the "toolsources" module is not plugged in.</summary>
        public IReadOnlyList<NetIntelligentChat.Core.Extensibility.IChatToolSource> ToolSources =>
            _toolSources?.Registry.Sources
            ?? (IReadOnlyList<NetIntelligentChat.Core.Extensibility.IChatToolSource>)new NetIntelligentChat.Core.Extensibility.IChatToolSource[0];

        /// <summary>Whether any module of the application has registered. Asks no module.</summary>
        internal bool HasToolSources => _toolSources?.Registry.Any == true;

        /// <summary>The modules of the application for the settings window, also those that do not work. Asks them on a background thread.</summary>
        internal Task<IReadOnlyList<NetIntelligentChat.Core.Extensibility.ChatToolSourceEntry>> FindToolSourcesAsync() => Task.Run(() =>
            _toolSources?.Registry.Entries ?? new NetIntelligentChat.Core.Extensibility.ChatToolSourceEntry[0]);

        /// <summary>
        /// Asks the application's modules for their tools on a background thread. Call it before <see cref="CreateConnection"/>: without it the modules are asked
        /// there, on the calling thread.
        /// </summary>
        public Task PrepareConversationAsync() => !HasToolSources ? Task.CompletedTask : Task.Run(() =>
        {
            try
            {
                _connected.Refresh();
                _toolSourcesFresh = true;
            }
            catch (Exception ex)
            {
                Log.Write("tool-sources-failed", new { type = ex.GetType().Name, ex.Message });
            }
        });

        /// <summary>
        /// Tells the user once about every module that is new or now comes from another assembly, and ties a permission given before the assembly was remembered
        /// to the assembly the module comes from now.
        /// </summary>
        private void NoticeNewToolSources(IChatSink sink)
        {
            var known = Settings;
            var news = _connected.Entries.Where(e => e.Source != null && !known.KnownToolSources.Contains(ChatSettings.KnownToolSourceKey(e.Id, e.Publisher))).ToList();
            var unpinned = _connected.Entries.Where(e => e.Publisher != null && known.IsToolSourceEnabled(e.Id) && !known.ToolSourcePublishers.ContainsKey(e.Id)).ToList();
            if (news.Count == 0 && unpinned.Count == 0)
                return;
            foreach (var entry in news.Where(e => !known.IsToolSourceEnabled(e.Id, e.Publisher)))
            {
                sink?.Notice(known.IsToolSourceEnabled(entry.Id)
                    ? Loc.F("Module “{0}” now comes from another add-in ({1}). It stays off until you switch it on again in the settings (Access).", entry.Title, entry.Publisher ?? "?")
                    : Loc.F("Module “{0}” offers its tools to the chat. If you trust it, switch it on in the settings (Access).", entry.Title));
            }
            try
            {
                lock (_gate)
                {
                    var updated = Settings.Clone();
                    updated.KnownToolSources.AddRange(news.Select(e => ChatSettings.KnownToolSourceKey(e.Id, e.Publisher)).Except(updated.KnownToolSources).ToList());
                    foreach (var entry in unpinned)
                        updated.ToolSourcePublishers[entry.Id] = entry.Publisher;
                    Store.Save(updated);
                    Settings = updated;
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Log.Write("tool-sources-not-remembered", new { ex.Message }); // the notice comes again next time
            }
        }

        /// <summary>The application's tools win over a module's tool with the same name; the module would seem broken without a word about it.</summary>
        private void NoticeHiddenModuleTools(IEnumerable<IMcpToolProvider> earlier, IChatSink sink)
        {
            var taken = new HashSet<string>(earlier.SelectMany(CompositeToolProvider.CatalogOf).Select(t => t.Name), StringComparer.Ordinal);
            var hidden = _connected.AllTools.Select(t => t.Name).Where(taken.Contains).ToList();
            if (hidden.Count == 0)
                return;
            Log.Write("tool-source-names-taken", new { hidden });
            sink?.Notice(Loc.F("Some tools of the modules are hidden because the application has tools with the same names: {0}", string.Join(", ", hidden)));
        }

        /// <summary>The chat is allowed in the application's current context (database, model) according to the list in the settings.</summary>
        public bool ContextAllowed => Settings.IsDatabaseAllowed(Context.Name);

        /// <summary>The chat history according to the current settings: empty if the user switched it off.</summary>
        public IChatHistory History
        {
            get
            {
                lock (_gate)
                {
                    if (_history == null)
                    {
                        _history = Settings.SaveHistory
                            ? (IChatHistory)new ChatHistoryStore(Paths.Chats, Protector, Settings.HistoryMaxChats, Log.Write)
                            : new NullChatHistory();
                    }
                    return _history;
                }
            }
        }

        /// <summary>Replaces the chat history (for interface snapshots: chats with a given modification time).</summary>
        internal void UsePreviewHistory(IChatHistory history)
        {
            lock (_gate)
                _history = history;
        }

        /// <summary>Chat commands from the plugged-in modules. Read on every message so that a new file works without a restart.</summary>
        public IReadOnlyList<SlashCommand> Commands() => _modules.OfType<ICommandModule>().SelectMany(m => m.Commands(Paths)).ToList();

        // ---- the chat window ----

        /// <summary>Opens the chat tab. If the tab is already open, does not create a second one but activates the open one.</summary>
        public void OpenChat() => Ui.Invoke(() => ShowTab());

        /// <summary>On the UI thread only: shows the chat tab and returns its view. A closed tab is reopened with the same view (the conversation is kept).</summary>
        private ChatView ShowTab()
        {
            if (_surface == null)
                throw new InvalidOperationException("The place to show the chat is not set: call ChatHostBuilder.Surface(...).");
            lock (_gate)
            {
                if (_view != null && TabIsOpen())
                {
                    try
                    {
                        _surface.Activate(Title);
                    }
                    catch (InvalidOperationException ex)
                    {
                        Log.Write("tab-activate-failed", new { ex.Message });
                    }
                    return _view;
                }

                if (_view == null)
                    _view = new ChatView(this);
                try
                {
                    _surface.Open(Title, _view);
                }
                catch (InvalidOperationException)
                {
                    // The element already lives elsewhere: take a new view, the old one will end.
                    Log.Write("view-reopen-conflict", null);
                    _view.Dispose();
                    _view = new ChatView(this);
                    _surface.Open(Title, _view);
                }
                return _view;
            }
        }

        /// <summary>Whether a tab with that title already exists. If the application did not answer, assume there is none.</summary>
        private bool TabIsOpen()
        {
            try
            {
                return _surface.IsOpen(Title);
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is NullReferenceException)
            {
                Log.Write("tab-titles-failed", new { ex.Message });
                return false;
            }
        }

        // ---- write confirmation: a card in the chat window, independent of the agent ----

        public async Task<ConfirmationDecision> RequestAsync(ConfirmationRequest request, TimeSpan timeout, CancellationToken cancellation)
        {
            var view = await Ui.InvokeAsync(() => ShowTab()).Task.ConfigureAwait(false);
            return await view.RequestConfirmationAsync(request, timeout, cancellation).ConfigureAwait(false);
        }

        // ---- the agent ----

        /// <summary>Creates the connection to the agent from the current settings. Throws <see cref="EngineConfigurationException"/> with a text for the user.</summary>
        public IAgentConnection CreateConnection(IChatSink sink)
        {
            if (_connected != null)
            {
                if (!_toolSourcesFresh)
                    _connected.Refresh();
                _toolSourcesFresh = false; // the next conversation asks again
                NoticeNewToolSources(sink);
            }
            var settings = Settings.Clone();
            foreach (var provider in settings.Providers)
            {
                Redactor.Add(provider.ApiKey);
                foreach (var header in provider.Headers.Where(h => h.Secret))
                    Redactor.Add(header.Value);
            }
            foreach (var server in settings.McpServers)
            {
                foreach (var item in server.Headers.Concat(server.Environment).Where(h => h.Secret))
                    Redactor.Add(item.Value);
            }

            if (settings.EngineId == EngineIds.BuiltIn)
            {
                var tools = BuildBuiltInTools(settings, sink, out var capabilities);
                var prompt = ChatPrompts.System(Profile, settings.ExtraInstructions, capabilities);
                var providerId = settings.BuiltIn.Id;
                var model = settings.ModelId;
                return new BuiltInAgentConnection(Http(), settings.BuiltIn, model, prompt, tools, sink, Log.Write, Profile.ToolServerName,
                    effort: () => Settings.GetEffort(providerId, model),
                    autoApprove: () => Mode.AutoApprove,
                    effortDropped: () => SetEffort(providerId, model, ""));
            }

            var engine = _modules.OfType<IEngineModule>().FirstOrDefault(m => m.Handles(settings.EngineId));
            if (engine == null)
                throw new EngineConfigurationException(Loc.F("Engine “{0}” is unavailable: this chat build has no external engines module. Choose the built-in agent in Settings.", EngineIds.DisplayName(settings.EngineId)));
            var engineCapabilities = new PromptCapabilities();
            if (_connected != null)
            {
                _connected.Report(sink);
                engineCapabilities.ToolSources = _connected.PromptLines();
                NoticeHiddenModuleTools(new[] { Tools }, sink);
            }
            return engine.CreateConnection(new EngineModuleContext
            {
                Profile = Profile,
                Settings = settings,
                Paths = Paths,
                Sink = sink,
                Log = Log.Write,
                Redactor = Redactor,
                SystemPrompt = ChatPrompts.System(Profile, settings.ExtraInstructions, engineCapabilities),
                HostTools = _engineTools,
                Version = Profile.Version,
            });
        }

        /// <summary>
        /// The tool set of the built-in agent: the application's tools are always first, then what the plugged-in modules added
        /// (files, web, extensions, the application's modules). External engines get the application's tools and those of its modules (through the bridge).
        /// </summary>
        internal IMcpToolProvider BuildBuiltInTools(ChatSettings settings, IChatSink sink, out PromptCapabilities capabilities)
        {
            capabilities = new PromptCapabilities();
            var providers = new List<IMcpToolProvider> { Tools };
            var owned = new List<IMcpToolProvider>();
            var dataSets = HasModule(ModuleIds.DataSets) ? new NetIntelligentChat.Core.Data.DataSetStore() : null;
            var context = new ToolModuleContext
            {
                Settings = settings,
                Paths = Paths,
                Confirmations = this,
                Mode = Mode,
                Log = Log.Write,
                Sink = sink,
                Http = Http,
                HttpNoRedirect = NoRedirectHttp,
                Providers = providers,
                Owned = owned,
                Capabilities = capabilities,
                DataSets = dataSets,
                FileAccess = _fileAccess,
                Access = this,
                ConnectedTools = _connected,
            };
            foreach (var module in _modules.OfType<IToolModule>())
                module.ContributeTools(context);
            if (_connected != null && providers.Contains(_connected))
                NoticeHiddenModuleTools(providers.TakeWhile(p => p != _connected), sink);
            if (_codeMode == null && providers.Count == 1 && dataSets == null && owned.Count == 0)
                return Tools;

            // The conversation owns the composite. Application tools are shared across conversations.
            var session = new CompositeToolProvider(providers, owned, dataSets);
            return _codeMode == null ? session : session.UseCodeMode(_codeMode);
        }

        /// <summary>The provider's model list (GET /models). The result is saved in the settings as a cache for the drop-down list.</summary>
        public async Task<List<string>> RefreshModelsAsync(string providerId, CancellationToken cancellation)
        {
            var provider = Settings.Providers.FirstOrDefault(p => p.Id == providerId) ?? Settings.BuiltIn;
            using (var http = HttpClients.Create(Log.Write))
            {
                var models = await new OpenAiChatClient(http, provider).ListModelsAsync(cancellation).ConfigureAwait(false);
                var updated = Settings.Clone();
                var target = updated.Providers.FirstOrDefault(p => p.Id == provider.Id);
                if (target != null)
                {
                    target.Models = models;
                    Store.Save(updated);
                    Settings = updated;
                }
                return models;
            }
        }

        /// <summary>The built-in agent's shared HttpClient; recreated after the settings change.</summary>
        private HttpClient Http()
        {
            lock (_gate)
                return _http ?? (_http = HttpClients.Create(Log.Write));
        }

        /// <summary>A client without automatic redirects: the web and extensions check every hop themselves.</summary>
        private HttpClient NoRedirectHttp()
        {
            lock (_gate)
                return _httpNoRedirect ?? (_httpNoRedirect = HttpClients.Create(Log.Write, followRedirects: false));
        }

        /// <summary>A client for the connection test in the settings window: a separate one so as not to depend on the chat's state.</summary>
        public HttpClient CreateHttpClient() => HttpClients.Create(Log.Write);

        /// <summary>Changes only the look: the settings are saved, but the chat is not restarted and the conversation is not interrupted.</summary>
        public void SetTheme(string mode)
        {
            var updated = Settings.Clone();
            updated.Theme = ThemeModes.Normalize(mode);
            Store.Save(updated);
            Settings = updated;
            ChatTheme.Apply(updated.Theme);
        }

        /// <summary>
        /// Remembers the reasoning effort for a model. The chat is not restarted and the conversation is not interrupted: the next request goes with the new value.
        /// Can be called from any thread.
        /// </summary>
        public void SetEffort(string providerId, string model, string effort)
        {
            ChatSettings updated;
            lock (_gate)
            {
                updated = Settings.Clone();
                updated.SetEffort(providerId, model, effort);
                Store.Save(updated);
                Settings = updated;
            }
            Log.Write("effort", new { model, effort = ReasoningEffort.Normalize(effort) });
            EffortChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// Remembers the model and the effort of an external engine. The chat is not restarted: the window passes the choice on to the running engine.
        /// </summary>
        internal void SetEngineChoice(string engineId, string model, string effort)
        {
            lock (_gate)
            {
                if (Settings.EngineId != engineId)
                    return;
                var updated = Settings.Clone();
                updated.ModelId = model;
                updated.EffortId = effort;
                updated.RememberEngine();
                Store.Save(updated);
                Settings = updated;
            }
            Log.Write("engine-choice-saved", new { engine = engineId, model, effort });
        }

        public void ApplySettings(ChatSettings settings)
        {
            var previous = Settings;
            if (previous != null) // the window worked on a copy: what the chat has remembered about the modules in the meantime stays
                settings.KnownToolSources = previous.KnownToolSources.Union(settings.KnownToolSources).ToList();
            Store.Save(settings);
            Settings = settings;
            _toolSourcesFresh = false;
            RenewEngineUpdates(previous);
            lock (_gate)
            {
                // A running answer still uses the old clients: they cannot be closed at once (the request would break with a false error), they will be closed later.
                RetireLater(_http);
                _http = null;
                RetireLater(_httpNoRedirect);
                _httpNoRedirect = null;
                if (previous == null || previous.SaveHistory != settings.SaveHistory || previous.HistoryMaxChats != settings.HistoryMaxChats)
                    _history = null;
            }
            Log.Write("settings-saved", new { engine = settings.EngineId, model = settings.ModelId, allowed = settings.AllowedDatabases });
            if (!UnattendedWritesAvailable && Mode.Level == AccessLevel.Auto)
                Mode.Set(AccessLevel.Ask); // the permission was withdrawn: writing without cards is switched off at once
            ApplyLanguage();
            try
            {
                _externalMcp?.Apply(settings.ExternalMcp);
            }
            catch (Exception ex)
            {
                Log.Write("external-mcp-settings-failed", new { error = ex.Message });
            }
            SettingsChanged?.Invoke(this, EventArgs.Empty);
        }

        private static void RetireLater(HttpClient client)
        {
            if (client == null)
                return;
            Task.Delay(TimeSpan.FromMinutes(5)).ContinueWith(_ =>
            {
                try
                {
                    client.Dispose();
                }
                catch (ObjectDisposedException)
                {
                    // Already closed.
                }
            });
        }

        /// <summary>Stops the chat: closes the view, the modules with resources (the external engines pipe) and the network clients. Also called when the application closes.</summary>
        public void Dispose()
        {
            lock (_gate)
            {
                if (_stopped)
                    return;
                _stopped = true;
            }
            Log.Write("host-stopping", null);
            ChatView view;
            lock (_gate)
            {
                view = _view;
                _view = null;
            }
            try
            {
                view?.Dispose();
            }
            catch (Exception ex)
            {
                Log.Write("shutdown-error", ex.GetType().Name + ": " + ex.Message);
            }
            try
            {
                _externalMcp?.Dispose();
            }
            catch (Exception ex)
            {
                Log.Write("shutdown-error", ex.GetType().Name + ": " + ex.Message);
            }
            foreach (var module in _modules.OfType<IDisposable>())
            {
                try
                {
                    module.Dispose();
                }
                catch (Exception ex)
                {
                    Log.Write("shutdown-error", ex.GetType().Name + ": " + ex.Message);
                }
            }
            Updates?.Dispose();
            EngineUpdates?.Dispose();
            _http?.Dispose();
            _httpNoRedirect?.Dispose();
        }

        /// <summary>Writes the reason of a startup failure next to the settings: a chat failure must not prevent the application from starting.</summary>
        public static void TryWriteStartupFailure(string productId, Exception ex)
        {
            try
            {
                var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), productId);
                Directory.CreateDirectory(directory);
                File.AppendAllText(Path.Combine(directory, "startup-failure.txt"), DateTime.Now.ToString("s") + " " + ex + Environment.NewLine);
            }
            catch (Exception)
            {
                // There is nowhere to write: continue silently.
            }
        }
    }
}
