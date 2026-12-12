using System;
using NetIntelligentChat.Core.Localization;
using System.Collections.Generic;
using NetIntelligentChat.Core.Extensibility;
using NetIntelligentChat.Core.Host;

namespace NetIntelligentChat.Core.Modules
{
    /// <summary>
    /// The Connected modules module: tool sources (<see cref="IChatToolSource"/>) that other modules of the application registered
    /// become tools of the built-in agent. A source works only if the user switched it on in the settings
    /// (the Access tab, <see cref="Settings.ChatSettings.IsToolSourceEnabled"/>); new sources are off by default.
    /// External engines (OpenCode, Goose) do not get these tools: the bridge passes them only the application's tools.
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
            var described = new List<string>();
            foreach (var source in Registry.Sources)
            {
                string id = null;
                string title = null;
                try
                {
                    id = source.Id;
                    title = string.IsNullOrWhiteSpace(source.Title) ? id : source.Title.Trim();
                    if (!context.Settings.IsToolSourceEnabled(id))
                        continue;
                    var tools = SourceTools.Create(source, context.Mode, context.Confirmations, context.Log);
                    if (tools.AllTools.Count == 0)
                        continue;
                    context.Providers.Add(tools);
                    described.Add("“" + title + "” (tools with the prefix " + id + "_)" + Describe(source));
                    context.Log("tool-source", new { source = id, tools = tools.AllTools.Count });
                }
                catch (Exception ex)
                {
                    context.Log("tool-source-failed", new { source = id, type = ex.GetType().Name, ex.Message });
                    context.Sink?.Notice(Loc.F("Module “{0}” is not connected: {1}", title ?? id ?? "?", ex.Message));
                }
            }
            if (described.Count > 0)
                context.Capabilities.ToolSources = described;
        }

        private static string Describe(IChatToolSource source)
        {
            string text;
            try
            {
                text = (source.Description ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
            }
            catch (Exception)
            {
                return "";
            }
            if (text.Length == 0)
                return "";
            return ": " + (text.Length <= 300 ? text : text.Substring(0, 300) + "…");
        }
    }
}
