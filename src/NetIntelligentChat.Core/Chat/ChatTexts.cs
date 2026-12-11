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
                case "cancelled": return Loc.T("Ответ остановлен.");
                case "max_tokens": return Loc.T("Ответ оборван: модель достигла предела длины.");
                case "refusal": return Loc.T("Модель отказалась отвечать на этот запрос.");
                default: return null;
            }
        }

        public static string ToolStatus(string status)
        {
            switch (status)
            {
                case "completed": return Loc.T("готово");
                case "failed": return Loc.T("ошибка");
                case "declined": return Loc.T("отклонено");
                case "pending": return Loc.T("ожидает");
                default: return Loc.T("выполняется…");
            }
        }
    }
}
