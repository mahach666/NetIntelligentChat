using System;

namespace NetIntelligentChat.Core.Chat
{
    // A permission request from the agent in the ACP form: shared by the chat window and by engines that have questions of their own for the user.
    // It lies in the base, not in the external engines module: the interface of the conversation's event sink depends on it.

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
