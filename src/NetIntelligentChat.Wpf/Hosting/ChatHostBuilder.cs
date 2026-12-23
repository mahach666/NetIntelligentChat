using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Threading;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Settings;
using NetIntelligentChat.Core.Tools;

namespace NetIntelligentChat.Wpf.Hosting
{
    /// <summary>What the chat gives the application's tool factory: confirmations, the write mode, the log, the UI thread, the data folders.</summary>
    public sealed class ChatHostServices
    {
        public IConfirmationService Confirmations { get; set; }
        public WriteModeSwitch Mode { get; set; }
        public Action<string, object> Log { get; set; }
        public Dispatcher Ui { get; set; }
        public ChatPaths Paths { get; set; }
        public ChatProfile Profile { get; set; }

        /// <summary>Whether the user has a tool group switched on (<see cref="ChatProfile.ToolGroups"/>). Reads the settings on every call.</summary>
        public Func<string, bool> IsToolGroupEnabled { get; set; }

        /// <summary>
        /// The folders the user allowed the agent in the settings ("Access → Files"), as path checking rules. Reads the settings on every call;
        /// null only if file access is off. With the switch on but no folders listed the policy is still returned: <c>HasFolders</c> is false, and
        /// <c>AuthorizeAsync</c> asks the user on a card for the folder the agent needs (the answer applies at once). The host's tools that read or
        /// write files on the computer must check paths through it, with <c>AuthorizeAsync</c>.
        /// </summary>
        public Func<FolderPolicy> FilePolicy { get; set; }
    }

    /// <summary>
    /// Assembles the chat for the host application from parts: the profile (texts, name, prompt), the application's tools, the modules, the surface.
    /// Modules are plugged in explicitly: what is not added is not in the chat (neither settings nor tools).
    /// <code>
    /// var host = new ChatHostBuilder(profile, dispatcher)
    ///     .Context(new ChatContext("database", "server"))
    ///     .Surface(surface)
    ///     .Tools(services => new MyTools(services.Confirmations, services.Mode))
    ///     .Module(new FilesModule()).Module(new WebModule())
    ///     .Build();
    /// </code>
    /// </summary>
    public sealed class ChatHostBuilder
    {
        internal ChatProfile Profile { get; }
        internal Dispatcher Ui { get; }
        internal ChatContext ContextValue { get; private set; } = ChatContext.None;
        internal IChatSurface SurfaceValue { get; private set; }
        internal IntPtr SettingsOwnerHandle { get; private set; }

        /// <summary>
        /// Set the native parent for the settings window of a docked view without a WPF window. The window then does not block the host application,
        /// only the chat. Do not recreate the chat host while <see cref="ChatHost.SettingsOpen"/> is true: that closes the window without saving.
        /// </summary>
        public ChatHostBuilder SettingsOwner(IntPtr handle)
        {
            SettingsOwnerHandle = handle;
            return this;
        }
        internal Func<ChatHostServices, IMcpToolProvider> ToolsFactory { get; private set; }
        internal CodeModeOptions CodeMode { get; private set; }
        internal List<IChatModule> Modules { get; } = new List<IChatModule>();
        internal string LocalAppDataValue { get; private set; } = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        internal ISecretProtector ProtectorValue { get; private set; }
        internal Func<bool, System.Threading.CancellationToken, System.Threading.Tasks.Task<ChatUpdate>> UpdateCheck { get; private set; }

        /// <summary>Enable the Updates tab. The callback receives true for a manual check. Background checks require user opt-in.</summary>
        public ChatHostBuilder Updates(Func<bool, System.Threading.CancellationToken, System.Threading.Tasks.Task<ChatUpdate>> check)
        {
            UpdateCheck = check ?? throw new ArgumentNullException(nameof(check));
            return this;
        }

        internal Func<ChatSettings> DefaultsValue { get; private set; }
        internal Func<bool?> HostThemeValue { get; private set; }
        internal Func<string> HostLanguageValue { get; private set; }

        public ChatHostBuilder(ChatProfile profile, Dispatcher ui)
        {
            Profile = profile ?? throw new ArgumentNullException(nameof(profile));
            Ui = ui ?? throw new ArgumentNullException(nameof(ui));
        }

        /// <summary>The application's current context (database, model): shown in the header, the allowed list is checked against it.</summary>
        public ChatHostBuilder Context(ChatContext context)
        {
            ContextValue = context ?? ChatContext.None;
            return this;
        }

        public ChatHostBuilder Surface(IChatSurface surface)
        {
            SurfaceValue = surface;
            return this;
        }

        /// <summary>The application's tools. They always come first in the agent's set.</summary>
        public ChatHostBuilder Tools(Func<ChatHostServices, IMcpToolProvider> factory)
        {
            ToolsFactory = factory;
            return this;
        }

        /// <summary>Expose discovery and JavaScript execution for all built-in agent tools, including modules
        /// added later. The external MCP endpoint and ACP engines keep the application's original tools.</summary>
        public ChatHostBuilder UseCodeMode(CodeModeOptions options = null)
        {
            CodeMode = options ?? new CodeModeOptions();
            return this;
        }

        internal NetIntelligentChat.Core.Modules.IHostCallExecutor ModuleCallExecutor { get; private set; }
        internal TimeSpan? ModuleCallTimeout { get; private set; }

        /// <summary>
        /// Let the application's modules work in its API context through <c>HostCalls</c>: the executor runs their code there. Without it the modules have to
        /// get to the right thread themselves.
        /// </summary>
        /// <param name="timeout">How long one call of a module's tool may take, the wait for the application included; work the application has already begun is
        /// waited for once more as long. 120 seconds by default.</param>
        public ChatHostBuilder ModuleCalls(NetIntelligentChat.Core.Modules.IHostCallExecutor executor, TimeSpan? timeout = null)
        {
            ModuleCallExecutor = executor ?? throw new ArgumentNullException(nameof(executor));
            ModuleCallTimeout = timeout;
            return this;
        }

        internal Func<IMcpToolProvider, IMcpToolProvider, IMcpToolProvider> EngineToolsFactory { get; private set; }

        /// <summary>
        /// How external engines get their tools: the function receives the application's tools and the tools of the connected modules and returns one provider.
        /// It is called once; both providers change their lists live. By default they are simply joined, the application's tools first. For hosts that show
        /// the engines something else than the plain list, for example a code mode. Without the module <c>toolsources</c> there is nothing to join and it is not called.
        /// </summary>
        public ChatHostBuilder EngineTools(Func<IMcpToolProvider, IMcpToolProvider, IMcpToolProvider> combine)
        {
            EngineToolsFactory = combine ?? throw new ArgumentNullException(nameof(combine));
            return this;
        }

        public ChatHostBuilder Module(IChatModule module)
        {
            if (module == null)
                throw new ArgumentNullException(nameof(module));
            if (Modules.Any(m => m.Id == module.Id))
                throw new InvalidOperationException("Module “" + module.Id + "” is already plugged in.");
            Modules.Add(module);
            return this;
        }

        /// <summary>Plugs in all the built-in tool modules: files, web, MCP extensions, the external MCP server, rules and commands, result sets, plugged-in application modules.</summary>
        public ChatHostBuilder StandardModules()
        {
            Module(new Core.Modules.UserContentModule());
            Module(new Core.Modules.FilesModule { Preview = new ImageFilePreview() });
            Module(new Core.Modules.DataSetsModule());
            Module(new Core.Modules.WebModule());
            Module(new Core.Modules.AccountsModule());
            Module(new Core.Modules.ToolSourcesModule());
            Module(new Core.Modules.ExternalMcpModule());
            return Module(new Core.Modules.McpExtensionsModule());
        }

        /// <summary>The directory in which the data folder is created (%LocalAppData% by default). Needed by interface snapshots and tests.</summary>
        public ChatHostBuilder DataRoot(string localAppData)
        {
            LocalAppDataValue = localAppData;
            return this;
        }

        /// <summary>Protection of secrets in the settings and the history. The current Windows user's DPAPI by default.</summary>
        public ChatHostBuilder Protector(ISecretProtector protector)
        {
            ProtectorValue = protector;
            return this;
        }

        /// <summary>First-run settings: your own providers, theme, the default write mode. Applied while the user has no settings file.</summary>
        public ChatHostBuilder Defaults(Func<ChatSettings> defaults)
        {
            DefaultsValue = defaults;
            return this;
        }

        /// <summary>
        /// The application's theme for the "auto" mode (true dark, false light, null unknown): the chat follows the host's theme, not Windows.
        /// Called on the UI thread when windows are shown; exceptions and null lead to the Windows theme.
        /// </summary>
        public ChatHostBuilder HostTheme(Func<bool?> prefersDark)
        {
            HostThemeValue = prefersDark;
            return this;
        }

        /// <summary>
        /// The application's language for the "auto" mode (a culture name: "ru", "en-US"; null: unknown): the chat speaks the host's language, not Windows.
        /// Called on the UI thread at start and after the settings change; exceptions and null lead to the Windows language.
        /// </summary>
        public ChatHostBuilder HostLanguage(Func<string> language)
        {
            HostLanguageValue = language;
            return this;
        }

        public ChatHost Build()
        {
            if (ToolsFactory == null)
                throw new InvalidOperationException("The application's tools are not set: call Tools(...) (an empty set is fine).");
            var host = new ChatHost(this);
            host.StartExternalMcp();
            return host;
        }
    }
}
