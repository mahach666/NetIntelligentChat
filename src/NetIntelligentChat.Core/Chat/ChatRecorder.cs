using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.History;

namespace NetIntelligentChat.Core.Chat
{
    /// <summary>
    /// A layer between the agent and the chat window: everything the user sees is also recorded into a <see cref="ChatRecord"/> and saved
    /// in the history (after the user's message and at the end of a turn). The window gets the events unchanged.
    /// </summary>
    public sealed class ChatRecorder : IChatSink
    {
        private const int MaxThoughtChars = 4000;

        private readonly IChatSink _inner;
        private readonly IChatHistory _history;
        private readonly Func<JArray> _agentHistory;
        private readonly Action<string, object> _log;
        private readonly object _gate = new object();

        public ChatRecorder(IChatSink inner, ChatRecord record, IChatHistory history, Func<JArray> agentHistory = null, Action<string, object> log = null)
        {
            _inner = inner ?? throw new ArgumentNullException(nameof(inner));
            Record = record ?? throw new ArgumentNullException(nameof(record));
            _history = history ?? new NullChatHistory();
            _agentHistory = agentHistory;
            _log = log;
        }

        public ChatRecord Record { get; }

        /// <summary>The user's message: recorded and saved at once, so that the chat does not vanish if the host is closed in the middle of an answer.</summary>
        public void UserMessage(string text)
        {
            lock (_gate)
            {
                Record.Items.Add(new TranscriptItem { Kind = TranscriptKind.User, Text = text });
                if (string.IsNullOrWhiteSpace(Record.Title))
                    Record.Title = ChatRecord.TitleFrom(text);
            }
            Save();
        }

        /// <summary>What was said before the newest message of the user, for an agent that has no memory of it; null: nothing.</summary>
        public string EarlierConversation() => EarlierConversation(Chat.EarlierConversation.MaxChars);

        public string EarlierConversation(int maxChars)
        {
            lock (_gate)
                return Chat.EarlierConversation.Text(Record.Items, maxChars);
        }

        public void StateChanged(ChatState state, string detail) => _inner.StateChanged(state, detail);

        public void AssistantText(string chunk)
        {
            Append(TranscriptKind.Assistant, chunk, int.MaxValue);
            _inner.AssistantText(chunk);
        }

        public void AssistantThought(string chunk)
        {
            Append(TranscriptKind.Thought, chunk, MaxThoughtChars);
            _inner.AssistantThought(chunk);
        }

        public void ToolActivity(string id, string title, string status)
        {
            lock (_gate)
            {
                var item = Record.Items.LastOrDefault(i => i.Kind == TranscriptKind.Tool && i.ToolId == id);
                if (item == null)
                {
                    item = new TranscriptItem { Kind = TranscriptKind.Tool, ToolId = id };
                    Record.Items.Add(item);
                }
                if (!string.IsNullOrWhiteSpace(title))
                    item.Text = title;
                item.Status = status;
            }
            _inner.ToolActivity(id, title, status);
        }

        public void TurnFinished(string stopReason)
        {
            lock (_gate)
            {
                var last = Record.Items.LastOrDefault();
                if (Record.Goal?.Running == true && last?.Kind == TranscriptKind.Assistant)
                    last.Text = ChatGoal.VisibleAnswer(last.Text);
            }
            var notice = ChatTexts.StopNotice(stopReason);
            if (notice != null)
                lock (_gate)
                    Record.Items.Add(new TranscriptItem { Kind = TranscriptKind.Notice, Text = notice });
            Save();
            _inner.TurnFinished(stopReason);
        }

        public void Error(string message)
        {
            lock (_gate)
                Record.Items.Add(new TranscriptItem { Kind = TranscriptKind.Error, Text = message });
            Save();
            _inner.Error(message);
        }

        public void Notice(string message)
        {
            lock (_gate)
                Record.Items.Add(new TranscriptItem { Kind = TranscriptKind.Notice, Text = message });
            _inner.Notice(message);
        }

        public Task<string> AskPermissionAsync(AcpPermissionRequest request, CancellationToken cancellation) =>
            _inner.AskPermissionAsync(request, cancellation);

        /// <summary>Saves the chat. Disk errors are not passed on to the chat: the history must not break the work.</summary>
        public void Save()
        {
            try
            {
                lock (_gate)
                {
                    if (!Record.Items.Any(i => i.Kind == TranscriptKind.User))
                        return;
                    if (_agentHistory != null)
                        Record.AgentHistory = _agentHistory();
                    _history.Save(Record);
                }
            }
            catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException || ex is Newtonsoft.Json.JsonException)
            {
                _log?.Invoke("history-save-failed", ex.Message);
            }
        }

        private void Append(TranscriptKind kind, string chunk, int limit)
        {
            if (string.IsNullOrEmpty(chunk))
                return;
            lock (_gate)
            {
                var last = Record.Items.Count > 0 ? Record.Items[Record.Items.Count - 1] : null;
                if (last == null || last.Kind != kind)
                {
                    last = new TranscriptItem { Kind = kind, Text = "" };
                    Record.Items.Add(last);
                }
                var current = last.Text ?? "";
                if (current.Length < limit)
                {
                    var room = limit - current.Length;
                    last.Text = current + (chunk.Length > room ? chunk.Substring(0, room) : chunk);
                }
            }
        }
    }
}
