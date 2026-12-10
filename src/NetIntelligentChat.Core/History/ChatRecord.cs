using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;

namespace NetIntelligentChat.Core.History
{
    public enum TranscriptKind
    {
        User,
        Assistant,
        /// <summary>Рассуждения модели, если провайдер их присылает.</summary>
        Thought,
        Tool,
        Notice,
        Error,
    }

    /// <summary>Одна строка беседы так, как её видит пользователь.</summary>
    public sealed class TranscriptItem
    {
        public TranscriptKind Kind { get; set; }
        public string Text { get; set; }

        /// <summary>Для <see cref="TranscriptKind.Tool"/>: идентификатор вызова и его последний статус (in_progress, completed, failed).</summary>
        public string ToolId { get; set; }
        public string Status { get; set; }
    }

    /// <summary>Сохранённый чат: что видел пользователь и, для встроенного агента, история сообщений модели, чтобы продолжить беседу.</summary>
    public sealed class ChatRecord
    {
        public const int CurrentVersion = 1;
        public const int MaxTitleLength = 70;

        public int Version { get; set; } = CurrentVersion;
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string Title { get; set; }
        public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedUtc { get; set; } = DateTime.UtcNow;

        /// <summary>Какой агент вёл чат (<c>EngineIds</c>) и какая модель.</summary>
        public string EngineId { get; set; }
        public string Provider { get; set; }
        public string Model { get; set; }

        public List<TranscriptItem> Items { get; set; } = new List<TranscriptItem>();

        /// <summary>Сообщения в формате OpenAI. Только у встроенного агента: у внешних движков продолжить беседу после перезапуска нельзя.</summary>
        public JArray AgentHistory { get; set; }

        /// <summary>Название по первой реплике пользователя: первая строка, не длиннее <see cref="MaxTitleLength"/> знаков.</summary>
        public static string TitleFrom(string text)
        {
            var line = (text ?? "").Replace("\r", "").Split('\n')[0].Trim();
            if (line.Length == 0)
                return "Новый чат";
            return line.Length <= MaxTitleLength ? line : line.Substring(0, MaxTitleLength - 1).TrimEnd() + "…";
        }
    }

    /// <summary>Строка списка чатов.</summary>
    public sealed class ChatSummary
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public DateTime UpdatedUtc { get; set; }
        public string Model { get; set; }
        public string EngineId { get; set; }

        /// <summary>Сколько реплик пользователя в чате.</summary>
        public int Messages { get; set; }
    }
}
