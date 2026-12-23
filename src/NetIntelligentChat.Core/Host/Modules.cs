using System;
using System.Collections.Generic;
using System.Net.Http;
using NetIntelligentChat.Core.Agent;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Settings;

namespace NetIntelligentChat.Core.Host
{
    /// <summary>
    /// A pluggable part of the chat. The host assembles the chat from the modules it needs: without a module its settings are not in the window and its tools are not available to the agent.
    /// Identifiers of the built-in modules: <see cref="ModuleIds"/>.
    /// </summary>
    public interface IChatModule
    {
        string Id { get; }
    }

    public static class ModuleIds
    {
        public const string Files = "files";
        public const string Web = "web";
        public const string McpExtensions = "mcp";
        public const string UserContent = "content";
        public const string ExternalEngines = "engines";
        public const string DataSets = "datasets";

        /// <summary>Sign in to a provider account (OAuth in the browser) instead of pasting an API key.</summary>
        public const string Accounts = "accounts";
        public const string ToolSources = "toolsources";

        /// <summary>The chat's own MCP server for external agents over loopback HTTP (off until the user turns it on).</summary>
        public const string ExternalMcp = "externalmcp";
    }

    /// <summary>A module that adds tools to the built-in agent. Called when a conversation is created, with a snapshot of the settings.</summary>
    public interface IToolModule : IChatModule
    {
        void ContributeTools(ToolModuleContext context);
    }

    /// <summary>A module with its own chat commands ("/name").</summary>
    public interface ICommandModule : IChatModule
    {
        IReadOnlyList<Extensions.SlashCommand> Commands(ChatPaths paths);
    }

    /// <summary>A module that creates the connection to an agent for an engine that is not in the core (an external process).</summary>
    public interface IEngineModule : IChatModule
    {
        bool Handles(string engineId);

        IAgentConnection CreateConnection(EngineModuleContext context);
    }

    /// <summary>
    /// An optional part of an engine module: finds the agent programs of this computer the chat can work with right away, each with its own sign-in.
    /// Offered on the first screen while no model is set up.
    /// </summary>
    public interface IInstalledEngines
    {
        /// <summary>Engine identifiers and names. Looks at files only and may take a while: not for the UI thread.</summary>
        IReadOnlyList<KeyValuePair<string, string>> FindInstalled(ChatSettings settings, ChatPaths paths, ChatProfile profile);
    }

    /// <summary>An optional part of an engine module: what is known about an engine while it does not run, and news about its program.</summary>
    public interface IEngineCatalog
    {
        /// <summary>The models remembered from the last start or check. Reads a small file; never null.</summary>
        EngineState Known(string engineId, ChatPaths paths);

        /// <summary>
        /// Compares the program of the selected engine with the newest published version. The answer has an install action when the chat can update it;
        /// the caller has to end the running program before the action. Null: this engine has nothing to compare.
        /// </summary>
        System.Threading.Tasks.Task<ChatUpdate> CheckUpdateAsync(EngineUpdateContext context, System.Threading.CancellationToken cancellation);
    }

    /// <summary>Everything the check for a newer engine program needs from the host.</summary>
    public sealed class EngineUpdateContext
    {
        public ChatSettings Settings { get; set; }
        public ChatPaths Paths { get; set; }
        public ChatProfile Profile { get; set; }
        public Func<HttpClient> Http { get; set; }
        public Action<string, object> Log { get; set; }
    }

    /// <summary>Everything a tool module receives from the host.</summary>
    public sealed class ToolModuleContext
    {
        public ChatSettings Settings { get; set; }
        public ChatPaths Paths { get; set; }
        public IConfirmationService Confirmations { get; set; }
        public WriteModeSwitch Mode { get; set; }
        public Action<string, object> Log { get; set; }
        public IChatSink Sink { get; set; }
        public Func<HttpClient> Http { get; set; }

        /// <summary>
        /// The live rules of file access (the settings, “read any folder”, folders allowed on a card, the card itself). Null if the host does not
        /// provide it: the module then works from the settings snapshot in <see cref="Settings"/> and never asks.
        /// </summary>
        public Tools.FileAccessBroker FileAccess { get; set; }

        /// <summary>Where “Always allow” on a card is saved. Null if the host does not keep it.</summary>
        public IAccessMemory Access { get; set; }

        /// <summary>The result sets of this conversation; null if the Result sets module is not plugged in.</summary>
        public Data.DataSetStore DataSets { get; set; }

        /// <summary>A client without automatic redirects: the web and extensions check every hop themselves.</summary>
        public Func<HttpClient> HttpNoRedirect { get; set; }

        /// <summary>The tools of the application's modules, already refreshed for this conversation. Null: the Connected modules module asks the modules itself.</summary>
        public Core.Modules.ConnectedTools ConnectedTools { get; set; }

        /// <summary>Tool providers in priority order; the application's tools already come first.</summary>
        public IList<IMcpToolProvider> Providers { get; set; }

        /// <summary>The providers whose resources the set releases together with the conversation.</summary>
        public IList<IMcpToolProvider> Owned { get; set; }

        /// <summary>What is enabled on top of the application's tools: it goes into the system prompt.</summary>
        public PromptCapabilities Capabilities { get; set; }
    }

    /// <summary>Everything the external engines module receives from the host.</summary>
    public sealed class EngineModuleContext
    {
        public ChatProfile Profile { get; set; }
        public ChatSettings Settings { get; set; }
        public ChatPaths Paths { get; set; }
        public IChatSink Sink { get; set; }
        public Action<string, object> Log { get; set; }
        public SecretRedactor Redactor { get; set; }

        /// <summary>The system prompt with the enabled capabilities taken into account.</summary>
        public string SystemPrompt { get; set; }

        /// <summary>The tools the engine receives through the bridge: the application's own and those of its connected modules. The same object for every connection.</summary>
        public IMcpToolProvider HostTools { get; set; }

        public string Version { get; set; }
    }

    /// <summary>
    /// An optional part of the application's tool provider: the full list of tools regardless of the write mode.
    /// External engines need it to grant read and write permissions by name.
    /// </summary>
    public interface IToolCatalog
    {
        IReadOnlyList<McpToolDefinition> AllTools { get; }
    }
}

namespace NetIntelligentChat.Core.Host
{
    /// <summary>The engine cannot be started because of the settings or the build: no file, invalid JSON, no module. The text is shown to the user as is.</summary>
    public sealed class EngineConfigurationException : Exception
    {
        public EngineConfigurationException(string message) : base(message)
        {
        }
    }
}
