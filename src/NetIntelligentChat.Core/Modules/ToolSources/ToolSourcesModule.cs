using NetIntelligentChat.Core.Extensibility;
using NetIntelligentChat.Core.Host;

namespace NetIntelligentChat.Core.Modules
{
    /// <summary>
    /// The Connected modules module: tool sources (<see cref="IChatToolSource"/>) that other modules of the application registered
    /// become tools of the agent (<see cref="ConnectedTools"/>). A source works only if the user switched it on in the settings
    /// (the Access tab, <see cref="Settings.ChatSettings.IsToolSourceEnabled(string)"/>); new sources are off by default.
    /// External engines get these tools through the bridge together with the application's tools; the external MCP server does not offer them.
    /// </summary>
    public sealed class ToolSourcesModule : IToolModule
    {
        public ToolSourcesModule(ChatToolSourceRegistry registry = null)
        {
            Registry = registry ?? ChatToolSourceRegistry.Default;
        }

        public string Id => ModuleIds.ToolSources;

        public ChatToolSourceRegistry Registry { get; }

        public void ContributeTools(ToolModuleContext context)
        {
            var connected = context.ConnectedTools;
            if (connected == null)
            {
                connected = new ConnectedTools(Registry, () => context.Settings, context.Mode, context.Confirmations, context.Log);
                connected.Refresh();
            }
            connected.Report(context.Sink);
            var lines = connected.PromptLines();
            if (lines.Count == 0)
                return;
            context.Providers.Add(connected);
            context.Capabilities.ToolSources = lines;
        }
    }
}
