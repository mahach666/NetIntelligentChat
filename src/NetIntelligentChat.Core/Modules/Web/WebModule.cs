using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Tools;

namespace NetIntelligentChat.Core.Modules
{
    /// <summary>Модуль «Сеть»: агент читает страницы по адресам (инструмент web_fetch); новые узлы подтверждает пользователь.</summary>
    public sealed class WebModule : IToolModule
    {
        public string Id => ModuleIds.Web;

        public void ContributeTools(ToolModuleContext context)
        {
            if (!context.Settings.Web.Enabled)
                return;
            context.Providers.Add(new WebTools(context.HttpNoRedirect(), context.Confirmations, context.Settings.Web.AllowedHosts, context.Log));
            context.Capabilities.Web = true;
        }
    }
}
