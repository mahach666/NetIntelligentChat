using NetIntelligentChat.Core.Localization;

namespace NetIntelligentChat.Core.Chat
{
    /// <summary>Тексты, которые чат показывает пользователю по событиям агента. В Core, чтобы окно и история показывали одно и то же.</summary>
    public static class ChatTexts
    {
        /// <summary>Пояснение к причине остановки хода или null, если ход закончился обычно.</summary>
        public static string StopNotice(string stopReason)
        {
            switch (stopReason)
            {
                case "cancelled": return Loc.T("The answer was stopped.");
                case "max_tokens": return Loc.T("The answer was cut off: the model reached its length limit.");
                case "refusal": return Loc.T("The model declined to answer this request.");
                default: return null;
            }
        }

        public static string ToolStatus(string status)
        {
            switch (status)
            {
                case "completed": return Loc.T("done");
                case "failed": return Loc.T("error");
                case "declined": return Loc.T("declined");
                case "pending": return Loc.T("waiting");
                default: return Loc.T("running…");
            }
        }
    }
}
