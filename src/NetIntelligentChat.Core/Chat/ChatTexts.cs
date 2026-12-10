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
                case "cancelled": return "Ответ остановлен.";
                case "max_tokens": return "Ответ оборван: модель достигла предела длины.";
                case "refusal": return "Модель отказалась отвечать на этот запрос.";
                default: return null;
            }
        }

        public static string ToolStatus(string status)
        {
            switch (status)
            {
                case "completed": return "готово";
                case "failed": return "ошибка";
                case "declined": return "отклонено";
                case "pending": return "ожидает";
                default: return "выполняется…";
            }
        }
    }
}
