using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace NetIntelligentChat.Core.History
{
    public enum TranscriptKind
    {
        User,
        Assistant,
        /// <summary>The model's reasoning, if the provider sends it.</summary>
        Thought,
        Tool,
        Notice,
        Error,
    }

    /// <summary>One line of the conversation as the user sees it.</summary>
    public sealed class TranscriptItem
    {
        public TranscriptKind Kind { get; set; }
        public string Text { get; set; }

        /// <summary>For <see cref="TranscriptKind.Tool"/>: the call identifier and its last status (in_progress, completed, failed).</summary>
        public string ToolId { get; set; }
        public string Status { get; set; }
    }

    /// <summary>A saved chat: what the user saw and, for the built-in agent, the model message history so that the conversation can continue.</summary>
    public sealed class ChatRecord
    {
        public const int CurrentVersion = 1;
        public const int MaxTitleLength = 70;

        public int Version { get; set; } = CurrentVersion;
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Title { get; set; }
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>Which agent ran the chat (<c>EngineIds</c>) and which model.</summary>
        public string EngineId { get; set; }
        public string Provider { get; set; }
        public string Model { get; set; }
        public Chat.ChatGoal Goal { get; set; }

        public List<TranscriptItem> Items { get; set; } = new List<TranscriptItem>();

        /// <summary>Messages in the OpenAI format. Only for the built-in agent; an external engine gets the text of <see cref="Items"/> instead, see <see cref="Chat.EarlierConversation"/>.</summary>
        public JArray AgentHistory { get; set; }

        /// <summary>A title from the user's first message: the first line, no longer than <see cref="MaxTitleLength"/> characters.</summary>
        public static string TitleFrom(string text)
        {
            var line = (text ?? "").Replace("\r", "").Split('\n')[0].Trim();
            if (line.Length == 0)
                return "New chat";
            return line.Length <= MaxTitleLength ? line : line.Substring(0, MaxTitleLength - 1).TrimEnd() + "…";
        }
    }

    /// <summary>A row of the chat list.</summary>
    public sealed class ChatSummary
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public DateTime UpdatedUtc { get; set; }
        public string Model { get; set; }
        public string EngineId { get; set; }

        /// <summary>How many user messages the chat has.</summary>
        public int Messages { get; set; }
    }
}
