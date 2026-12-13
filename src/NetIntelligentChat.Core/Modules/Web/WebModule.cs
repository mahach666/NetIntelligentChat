using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Tools;

namespace NetIntelligentChat.Core.Modules
{
    /// <summary>The Web module: the agent reads pages by address (the web_fetch tool); the user confirms new hosts.</summary>
    public sealed class WebModule : IToolModule
    {
        public string Id => ModuleIds.Web;

        public void ContributeTools(ToolModuleContext context)
        {
            if (!context.Settings.Web.Enabled)
            {
                context.Capabilities.WebOff = true;
                return;
            }
            context.Providers.Add(new WebTools(context.HttpNoRedirect(), context.Confirmations, context.Settings.Web.AllowedHosts, context.Log,
                context.Settings.Web.AllowAllHosts, context.Access));
            context.Capabilities.Web = true;
        }
    }
}
