using System;

namespace NetIntelligentChat.Core.Chat
{
    // Запрос разрешения от агента в форме ACP: общий для окна чата и для движков, у которых есть собственные вопросы пользователю.
    // Лежит в основе, а не в модуле внешних движков: на него опирается интерфейс приёмника событий беседы.

    public sealed class AcpPermissionOption
    {
        public string OptionId { get; set; }
        public string Name { get; set; }

        /// <summary>allow_once, allow_always, reject_once, reject_always.</summary>
        public string Kind { get; set; }

        public bool IsAllow => Kind != null && Kind.StartsWith("allow", StringComparison.Ordinal);
    }

    public sealed class AcpPermissionRequest
    {
        public string SessionId { get; set; }
        public string ToolCallId { get; set; }
        public string Title { get; set; }

        /// <summary>read, edit, delete, move, search, execute, think, fetch, switch_mode, other.</summary>
        public string Kind { get; set; }

        public string RawInput { get; set; }
        public AcpPermissionOption[] Options { get; set; }
    }
}
