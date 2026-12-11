using System;
using System.Collections.Generic;
using NetIntelligentChat.Core.Extensibility;
using NetIntelligentChat.Core.Host;

namespace NetIntelligentChat.Core.Modules
{
    /// <summary>
    /// Модуль «Подключённые модули»: источники инструментов (<see cref="IChatToolSource"/>), которые зарегистрировали другие модули приложения,
    /// становятся инструментами встроенного агента. Источник работает, только если пользователь включил его в настройках
    /// (вкладка «Доступ», <see cref="Settings.ChatSettings.IsToolSourceEnabled"/>); новые источники по умолчанию выключены.
    /// Внешние движки (OpenCode, Goose) эти инструменты не получают: мост передаёт им только инструменты приложения.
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
                    described.Add("«" + title + "» (инструменты с префиксом " + id + "_)" + Describe(source));
                    context.Log("tool-source", new { source = id, tools = tools.AllTools.Count });
                }
                catch (Exception ex)
                {
                    context.Log("tool-source-failed", new { source = id, type = ex.GetType().Name, ex.Message });
                    context.Sink?.Notice("Модуль «" + (title ?? id ?? "?") + "» не подключён: " + ex.Message);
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
