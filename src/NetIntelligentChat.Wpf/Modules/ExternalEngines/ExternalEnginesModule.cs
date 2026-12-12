using System;
using System.Collections;
using System.IO;
using System.Linq;
using NetIntelligentChat.Core.Acp;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Settings;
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
    internal sealed class ExternalEnginesModule : IEngineModule, IDisposable
    {
        private readonly Func<string> _bridgePath;
        private readonly SessionSecrets _secrets = new SessionSecrets();
        private readonly object _gate = new object();
        private PipeHost _pipe;

        /// <param name="bridgePath">Where the bridge is. Empty: the bridge subfolder next to the chat assembly.</param>
        public ExternalEnginesModule(Func<string> bridgePath = null)
        {
            _bridgePath = bridgePath ?? (() => ModulePaths.Bridge());
        }

        public string Id => ModuleIds.ExternalEngines;

        public bool Handles(string engineId) => engineId != EngineIds.BuiltIn;

        public IAgentConnection CreateConnection(EngineModuleContext context)
        {
            var settings = context.Settings;
            var bridge = _bridgePath();
            if (!File.Exists(bridge))
                throw new EngineConfigurationException(Loc.F("The nic-bridge.exe bridge for external engines was not found: {0}. Reinstall the module.", bridge));

            var catalog = context.HostTools as IToolCatalog;
            var all = catalog != null ? catalog.AllTools : context.HostTools.ListTools();

            PipeHost pipe;
            lock (_gate)
                pipe = _pipe ?? (_pipe = new PipeHost(new McpServer(context.HostTools, context.Profile.ToolServerName + "-chat", context.Version, null), context.HostTools, _secrets, context.Log));
            pipe.EnsureStarted();

            var environment = Environment.GetEnvironmentVariables().Cast<DictionaryEntry>()
                .GroupBy(e => (string)e.Key, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => (string)g.First().Value, StringComparer.OrdinalIgnoreCase);
            var launch = EngineProfiles.Build(new EngineBuildContext
            {
                Settings = settings,
                Paths = context.Paths,
                Profile = context.Profile,
                BridgePath = bridge,
                ReadTools = all.Where(t => t.ReadOnly).Select(t => t.Name).ToArray(),
                WriteTools = all.Where(t => !t.ReadOnly).Select(t => t.Name).ToArray(),
                HostEnvironment = environment,
                PathVariable = Environment.GetEnvironmentVariable("PATH"),
                ExtraDirectories = EngineLocator.WellKnownDirectories(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    context.Profile.ProductId),
            });
            context.Redactor.AddRange(launch.SecretValues);

            return new AcpAgentConnection(launch, new AcpConnectionOptions
            {
                BridgePath = bridge,
                PipeName = pipe.PipeName,
                Secrets = _secrets,
                SystemPrompt = context.SystemPrompt,
                ModelId = settings.ModelId,
                AskAgentPermissions = settings.AskAgentPermissions,
                WorkingDirectory = context.Paths.Workspace,
                ClientVersion = context.Version,
                ToolServerName = context.Profile.ToolServerName,
            }, context.Sink, context.Log);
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
