using System;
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
    /// Модуль «Внешние движки»: OpenCode, Goose или свой ACP-движок как отдельный процесс. Приложение отдаёт ему свои инструменты
    /// через мост nic-bridge.exe и именованный канал (доступ только у текущего пользователя и только с секретом сессии).
    /// Запускает внешние программы, поэтому в сборках для компаний с таким запретом модуль не подключают (или исключают при сборке:
    /// <c>NicWithExternalEngines=false</c>), и тогда в чате остаётся только встроенный агент.
    /// </summary>
    internal sealed class ExternalEnginesModule : IEngineModule, IDisposable
    {
        private readonly Func<string> _bridgePath;
        private readonly SessionSecrets _secrets = new SessionSecrets();
        private readonly object _gate = new object();
        private PipeHost _pipe;

        /// <param name="bridgePath">Где лежит мост. Пусто: подпапка bridge рядом со сборкой чата.</param>
        public ExternalEnginesModule(Func<string> bridgePath = null)
        {
            _bridgePath = bridgePath ?? (() => ModulePaths.Bridge());
            // Names of the catalog CLIs for the engine chip and the history notes (the core does not know the catalog).
            EngineIds.NameResolver = CliCatalog.CurrentName;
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

            CliCatalog.Reload(context.Paths);
            var launch = EngineProfiles.Build(EngineContexts.Create(
                settings, context.Paths, context.Profile, bridge,
                all.Where(t => t.ReadOnly).Select(t => t.Name), all.Where(t => !t.ReadOnly).Select(t => t.Name)));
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
