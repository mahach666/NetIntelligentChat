using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NetIntelligentChat.Core.Acp;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.Claude;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Rpc;
using NetIntelligentChat.Core.Settings;
using NetIntelligentChat.Core.Tools;
using NetIntelligentChat.Wpf.Hosting;
using NetIntelligentChat.Core.Localization;

namespace NetIntelligentChat.Wpf.Modules
{
    /// <summary>
    /// The External engines module: OpenCode, Goose or your own ACP engine as a separate process. The application gives it its tools
    /// through the nic-bridge.exe bridge and a named pipe (accessible only to the current user and only with the session secret).
    /// It starts external programs, so in builds for companies that forbid that the module is not plugged in (or is excluded at build time:
    /// <c>NicWithExternalEngines=false</c>), and then only the built-in agent remains in the chat.
    /// </summary>
    public sealed class ExternalEnginesModule : IEngineModule, IInstalledEngines, IEngineCatalog, IDisposable
    {
        private readonly Func<string> _bridgePath;
        private readonly SessionSecrets _secrets = new SessionSecrets();
        private readonly object _gate = new object();
        private PipeHost _pipe;
        private McpServer _server;

        /// <param name="bridgePath">Where the bridge is. Empty: the bridge subfolder next to the chat assembly.</param>
        public ExternalEnginesModule(Func<string> bridgePath = null)
        {
            _bridgePath = bridgePath ?? (() => ModulePaths.Bridge());
            // Names of the catalog CLIs for the engine chip and the history notes (the core does not know the catalog).
            EngineIds.NameResolver = CliCatalog.CurrentName;
        }

        public string Id => ModuleIds.ExternalEngines;

        public bool Handles(string engineId) => engineId != EngineIds.BuiltIn;

        /// <summary>Programs of the catalog only: OpenCode and Goose get a configuration of their own from the chat and need a provider and a key first.</summary>
        public IReadOnlyList<KeyValuePair<string, string>> FindInstalled(ChatSettings settings, ChatPaths paths, ChatProfile profile)
        {
            var catalog = CliCatalog.Current;
            var found = EngineContexts.Look(settings, paths, profile);
            return catalog.Where(e => found.TryGetValue(e.Id, out var presence) && presence == EnginePresence.Installed)
                .Select(e => new KeyValuePair<string, string>(e.Id, e.Name)).ToArray();
        }

        public EngineState Known(string engineId, ChatPaths paths) =>
            EngineModelCache.Known(paths, engineId, CliCatalog.Find(CliCatalog.Current, engineId)?.Protocol == EngineProtocol.ClaudeStream);

        /// <summary>Looks through folders and reads files, so it works outside the UI thread.</summary>
        public Task<ChatUpdate> CheckUpdateAsync(EngineUpdateContext context, CancellationToken cancellation) => Task.Run(() =>
        {
            var engine = CliCatalog.Find(CliCatalog.Current, context.Settings.EngineId);
            return engine == null
                ? Task.FromResult<ChatUpdate>(null)
                : EngineUpdateCheck.CheckAsync(engine, EngineContexts.Create(context.Settings, context.Paths, context.Profile, null), context.Http, context.Log, cancellation);
        }, cancellation);

        public IAgentConnection CreateConnection(EngineModuleContext context)
        {
            var settings = context.Settings;
            var bridge = _bridgePath();
            if (!File.Exists(bridge))
                throw new EngineConfigurationException(Loc.F("The nic-bridge.exe bridge for external engines was not found: {0}. Reinstall the module.", bridge));

            var catalog = context.HostTools as IToolCatalog;
            var all = catalog != null ? catalog.AllTools : context.HostTools.ListTools();

            PipeHost pipe;
            McpServer tools;
            lock (_gate)
            {
                if (_pipe == null)
                {
                    _server = new McpServer(context.HostTools, context.Profile.ToolServerName + "-chat", context.Version, null);
                    _pipe = new PipeHost(_server, context.HostTools, _secrets, context.Log);
                }
                pipe = _pipe;
                tools = _server;
            }
            pipe.EnsureStarted();

            CliCatalog.Reload(context.Paths);
            var launch = EngineProfiles.Build(EngineContexts.Create(
                settings, context.Paths, context.Profile, bridge,
                all.Where(t => t.ReadOnly).Select(t => t.Name), all.Where(t => !t.ReadOnly).Select(t => t.Name)));
            context.Redactor.AddRange(launch.SecretValues);

            var server = EngineProfiles.BridgeServerName(settings.EngineId, context.Profile.ToolServerName);
            var prompt = context.SystemPrompt;
            if (server != context.Profile.ToolServerName)
                prompt += "\nFor this application's data and actions use only the MCP server " + server + " connected to this session.";

            var options = new AcpConnectionOptions
            {
                BridgePath = bridge,
                PipeName = pipe.PipeName,
                Secrets = _secrets,
                SystemPrompt = prompt,
                ModelId = settings.ModelId,
                EffortId = settings.EffortId,
                Known = Known(settings.EngineId, context.Paths),
                RememberModels = models => EngineModelCache.Save(context.Paths, settings.EngineId, models),
                AskAgentPermissions = settings.AskAgentPermissions,
                WorkingDirectory = context.Paths.Workspace,
                ClientVersion = context.Version,
                ToolServerName = server,
                ReadTools = all.Where(t => t.ReadOnly).Select(t => t.Name).ToArray(),
                DescribeTool = (name, arguments) => (context.HostTools as IToolDescriber)?.Describe(name, arguments),
                TakeDeclined = tools.TakeDeclined,
            };
            return launch.Protocol == EngineProtocol.ClaudeStream
                ? (IAgentConnection)new ClaudeAgentConnection(launch, options, context.Sink, context.Log)
                : new AcpAgentConnection(launch, options, context.Sink, context.Log);
        }

        public void Dispose()
        {
            lock (_gate)
            {
                _pipe?.Dispose();
                _pipe = null;
            }
        }
    }
}
