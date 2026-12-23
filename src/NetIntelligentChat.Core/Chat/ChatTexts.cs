using NetIntelligentChat.Core.Localization;

namespace NetIntelligentChat.Core.Chat
{
    /// <summary>Texts the chat shows to the user for agent events. In Core so that the window and the history show the same thing.</summary>
    public static class ChatTexts
    {
        /// <summary>An explanation of why the turn stopped, or null if the turn ended normally.</summary>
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

        /// <summary>The label of a call as one row shows it, or null if there is none.</summary>
        public static string ToolTitle(string described) =>
            string.IsNullOrWhiteSpace(described) ? null : described.Length > 160 ? described.Substring(0, 160) + "…" : described;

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
