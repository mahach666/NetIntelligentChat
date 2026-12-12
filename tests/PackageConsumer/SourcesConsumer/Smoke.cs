using System.Windows.Threading;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Localization;
using NetIntelligentChat.Wpf.Hosting;

namespace SourcesConsumer
{
    public static class Smoke
    {
        /// <summary>Uses a type of the core package and of the window package: the references must resolve with nothing added by hand.</summary>
        public static ChatHost Create(Dispatcher ui)
        {
            var profile = new ChatProfile
            {
                ProductId = "Smoke",
                AppName = "Smoke test",
                ToolServerName = "smoke",
                SystemPrompt = "You are a test.",
            };
            var builder = new ChatHostBuilder(profile, ui).StandardModules();
#if NIC_ENGINES
            // The engines module is part of the build unless NicWithExternalEngines is false.
            builder.Module(new NetIntelligentChat.Wpf.Modules.ExternalEnginesModule());
#endif
            return builder.Build();
        }

        public static int Languages => LanguageCodes.Languages.Count;
    }
}
