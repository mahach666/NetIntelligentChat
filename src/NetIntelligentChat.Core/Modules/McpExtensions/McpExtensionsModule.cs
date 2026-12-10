using System;
using System.Linq;
using NetIntelligentChat.Core.Extensions;
using NetIntelligentChat.Core.Host;

namespace NetIntelligentChat.Core.Modules
{
    /// <summary>Модуль «Расширения»: серверы MCP, которые подключил пользователь (HTTP или локальный процесс), становятся инструментами агента.</summary>
    public sealed class McpExtensionsModule : IToolModule
    {
        public string Id => ModuleIds.McpExtensions;

        public void ContributeTools(ToolModuleContext context)
        {
            var servers = context.Settings.McpServers.Where(s => s.Enabled).ToList();
            if (servers.Count == 0)
                return;
            var extensions = new McpExtensions(servers, context.Settings.AllowLocalMcpServers,
                McpExtensions.DefaultTransports(context.HttpNoRedirect, context.Paths.Workspace, Environment.GetEnvironmentVariable("PATH")),
                context.Confirmations, context.Sink.Notice, context.Log);
            context.Providers.Add(extensions);
            context.Owned.Add(extensions);
            context.Capabilities.Extensions = true;
        }
    }
}
