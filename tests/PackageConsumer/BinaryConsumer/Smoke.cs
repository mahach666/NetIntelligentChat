using System.Windows.Threading;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Localization;
using NetIntelligentChat.Wpf.Hosting;

namespace BinaryConsumer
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
            return new ChatHostBuilder(profile, ui).StandardModules().UseCodeMode().Build();
        }

        public static bool UseParquet => NetIntelligentChat.Parquet.ParquetTable.ShouldStore("auto", 1024);

        public static int Languages => LanguageCodes.Languages.Count;
    }
}
