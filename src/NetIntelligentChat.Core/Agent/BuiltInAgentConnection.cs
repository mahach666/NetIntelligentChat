using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.Localization;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Settings;
using NetIntelligentChat.Core.Tools;

namespace NetIntelligentChat.Core.Agent
{
    /// <summary>
    /// The built-in agent: the loop "model request → host tool calls → answer" entirely inside the host process.
    /// It starts no external programs: the model is called over HTTP (an OpenAI-compatible API), the host's tools are called directly in the module's code,
    /// without a bridge or a pipe. Writing still goes only through the confirmation card in the host (inside the tools).
    /// </summary>
    public sealed class BuiltInAgentConnection : IAttachmentAgent, IRestorableAgent
    {
        public static string DisplayNameText => Loc.T("Built-in agent");
        private const int MaxToolResultChars = 40000;
        private const string TrimmedStub = "[result removed from the history to save context; call the tool again if you need it]";
        private const string ImageStub = "[image removed from the context; request it with the tool again if you need it]";
        private const string ImageMarker = "_img";

        /// <summary>How many of the latest messages with images stay in the context: every image costs thousands of tokens in every following request.</summary>
        private const int MaxImageMessages = 2;
        private const int ImageCostChars = 4000;

        private readonly OpenAiChatClient _client;
        private readonly IMcpToolProvider _tools;
        private readonly IChatSink _sink;
        private readonly BuiltInAgentSettings _settings;
        private readonly string _model;
        private readonly string _systemPrompt;
        private readonly Action<string, object> _log;
        private readonly string _toolLabel;
        private readonly List<JObject> _history = new List<JObject>();
        private readonly object _gate = new object();
        private CancellationTokenSource _current;
        private bool _started;
        private bool _imagesRejected;
        private bool _effortRejected;
        private readonly Func<string> _effort;
        private readonly Func<bool> _autoApprove;
        private readonly Action _effortDropped;

        /// <param name="effort">The reasoning effort chosen by the user (read before every request: a change applies from the next answer). Empty: do not send.</param>
        /// <param name="autoApprove">Writing goes without cards (the "No confirmations" mode): the model is told so in every request.</param>
        /// <param name="effortDropped">The provider rejected the effort: the host removes it from the settings of this model.</param>
        public BuiltInAgentConnection(HttpClient http, BuiltInAgentSettings settings, string model, string systemPrompt,
            IMcpToolProvider tools, IChatSink sink, Action<string, object> log = null, string toolLabel = null,
            Func<string> effort = null, Func<bool> autoApprove = null, Action effortDropped = null)
        {
            _effort = effort;
            _autoApprove = autoApprove;
            _effortDropped = effortDropped;
            _toolLabel = string.IsNullOrWhiteSpace(toolLabel) ? "tool" : toolLabel;
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _client = new OpenAiChatClient(http, settings);
            _tools = tools ?? throw new ArgumentNullException(nameof(tools));
            _sink = sink ?? throw new ArgumentNullException(nameof(sink));
            _model = (model ?? "").Trim();
            _systemPrompt = systemPrompt;
            _log = log;
        }

        public string DisplayName => DisplayNameText;

        public bool IsStarted => _started;

        public async Task StartAsync(CancellationToken cancellation)
        {
            // We do not call the model here: address and key errors are better shown at once, and provider errors come with the first answer.
            OpenAiChatClient.EndpointOf(_settings.BaseUrl);
            if (_model.Length == 0)
                throw new AgentException(Loc.T("No model is set. Choose a model under the input box or in Settings, for example gpt-4.1 or deepseek-chat."));

            // Extensions (external MCP servers) connect at start. An unavailable server does not stop the chat: it reports it with a note.
            if (_tools is IToolSession session)
                await session.InitializeAsync(cancellation).ConfigureAwait(false);
            _started = true;
        }

        /// <summary>Stops the current answer at once: the turn token cancels the model request and the tool, and the loop does not begin a new step.</summary>
        public void Cancel()
        {
            CancellationTokenSource current;
            lock (_gate)
                current = _current;
            try
            {
                current?.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The turn has already ended.
            }
        }

        public void Stop()
        {
            lock (_gate)
                _history.Clear();
            _started = false;
        }

        public string Diagnostics() => "";

        public JArray ExportHistory()
        {
            // Images do not go into the saved history: they are large and would be outdated when the chat is restored.
            lock (_gate)
                return new JArray(_history.Select(m => m["_attachment"] != null
                    ? Message("user", (string)m["_attachment"])
                    : IsImageMessage(m) ? ImageStubMessage() : m.DeepClone()));
        }

        public void RestoreHistory(JArray history)
        {
            lock (_gate)
            {
                _history.Clear();
                foreach (var message in (history ?? new JArray()).OfType<JObject>())
                    _history.Add((JObject)message.DeepClone());
            }
        }

        public void Dispose()
        {
            Stop();
            (_tools as IToolSession)?.Dispose();
        }

        public Task<string> PromptAsync(string text, CancellationToken parentCancellation) =>
            SendPromptAsync(new ChatPrompt(text), parentCancellation);

        public async Task<string> SendPromptAsync(ChatPrompt prompt, CancellationToken parentCancellation)
        {
            using (var turn = CancellationTokenSource.CreateLinkedTokenSource(parentCancellation))
            {
                lock (_gate)
                    _current = turn;
                try
                {
                    return await RunTurnAsync(prompt, turn.Token).ConfigureAwait(false);
                }
                finally
                {
                    lock (_gate)
                        _current = null;
                }
            }
        }

        private async Task<string> RunTurnAsync(ChatPrompt prompt, CancellationToken cancellation)
        {
            var user = Message("user", prompt.Content);
            if (prompt.Summary != prompt.Content)
                user["_attachment"] = prompt.Summary;
            if (prompt.Images.Count > 0)
            {
                if (_imagesRejected)
                {
                    _sink.Notice(Loc.T("Images unavailable. Only text will be sent."));
                    user["content"] = prompt.Content + ChatPrompt.NoImages;
                }
                else
                    user["content"] = ImageParts(prompt.Content, prompt.Images);
            }
            lock (_gate)
                _history.Add(user);

            var startCount = _history.Count - 1;
            var maxRounds = Math.Max(1, _settings.MaxToolRounds);
            try
            {
                for (var round = 1; round <= maxRounds; round++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    TrimHistory();

                    var definitions = _tools.ListTools();
                    var messages = BuildRequest(definitions, prompt.IsGoal);
                    var tools = definitions.Select(ToOpenAiTool).ToList();
                    var timer = Stopwatch.StartNew();
                    ModelResponse response;
                    try
                    {
                        response = await CompleteAsync(messages, tools, cancellation).ConfigureAwait(false);
                    }
                    catch (AgentException ex) when (HasImages(messages) && (ex.StatusCode == 400 || ex.StatusCode == 415 || ex.StatusCode == 422))
                    {
                        // The model or provider does not accept images: remove them from the context and repeat the request once.
                        _imagesRejected = true;
                        DropImages();
                        _log?.Invoke("images-rejected", new { model = _model, status = ex.StatusCode });
                        _sink.Notice(Loc.F("Model “{0}” did not accept the image: it seems unable to read pictures. Pictures are no longer sent in this chat; choose a model with image support if you need them.", _model));
                        messages = BuildRequest(definitions, prompt.IsGoal);
                        response = await CompleteAsync(messages, tools, cancellation).ConfigureAwait(false);
                    }
                    _log?.Invoke("model-request", new
                    {
                        round,
                        ms = timer.ElapsedMilliseconds,
                        model = _model,
                        messages = messages.Count,
                        toolsOffered = tools.Count,
                        requestChars = SizeOf(messages),
                        answerChars = response.Content?.Length ?? 0,
                        toolCalls = response.ToolCalls.Count,
                        finish = response.FinishReason,
                        promptTokens = response.PromptTokens,
                        completionTokens = response.CompletionTokens,
                    });

                    // The sink already received the raw signal. Replaying it can make the model repeat it on unrelated turns.
                    var content = prompt.IsGoal ? ChatGoal.VisibleAnswer(response.Content) : response.Content;
                    var assistant = Message("assistant", string.IsNullOrEmpty(content) ? null : content);
                    if ((!prompt.IsGoal || response.ToolCalls.Count > 0) && !string.IsNullOrEmpty(response.Reasoning))
                        assistant["reasoning_content"] = response.Reasoning; // providers that send reasoning expect it back together with the tool calls
                    if (response.ToolCalls.Count > 0)
                    {
                        assistant["tool_calls"] = new JArray(response.ToolCalls.Select((call, i) => new JObject
                        {
                            ["id"] = CallId(call, round, i),
                            ["type"] = "function",
                            ["function"] = new JObject { ["name"] = call.Name, ["arguments"] = string.IsNullOrWhiteSpace(call.Arguments) ? "{}" : call.Arguments },
                        }));
                    }
                    lock (_gate)
                        _history.Add(assistant);

                    if (response.ToolCalls.Count == 0)
                        return StopReason(response.FinishReason);

                    var images = new List<ToolImage>();
                    for (var i = 0; i < response.ToolCalls.Count; i++)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        var call = response.ToolCalls[i];
                        var id = CallId(call, round, i);
                        var result = await RunToolAsync(id, call, images, cancellation).ConfigureAwait(false);
                        lock (_gate)
                            _history.Add(new JObject { ["role"] = "tool", ["tool_call_id"] = id, ["content"] = result });
                    }

                    // A tool message can carry only text, so the images follow in a separate message.
                    if (images.Count > 0)
                    {
                        lock (_gate)
                            _history.Add(ImageMessage(images));
                    }
                }

                _sink.Notice(Loc.F("The step limit for one answer was reached ({0}). Type “continue” if the work should go on.", maxRounds));
                return "max_turn_requests";
            }
            catch (OperationCanceledException)
            {
                _log?.Invoke("turn-cancelled", null);
                RollBack(startCount, prompt.Summary, "[answer interrupted by the user]");
                throw;
            }
            catch (AgentException)
            {
                RollBack(startCount, null, null);
                throw;
            }
        }

        /// <summary>
        /// One model request with the reasoning effort. If the provider rejected exactly that (400/422 and reasoning, effort or thinking in the error text),
        /// the request is repeated without it, the user is told so, and the effort is not sent again until the end of the conversation.
        /// </summary>
        private async Task<ModelResponse> CompleteAsync(IReadOnlyList<JObject> messages, IReadOnlyList<JObject> tools, CancellationToken cancellation)
        {
            var chosen = _effortRejected ? "" : ReasoningEffort.Normalize(_effort?.Invoke());
            var request = ReasoningEffort.RequestFor(_settings.BaseUrl, chosen);
            try
            {
                return await _client.CompleteAsync(_model, messages, tools, _sink.AssistantText, _sink.AssistantThought, cancellation, request).ConfigureAwait(false);
            }
            catch (AgentException ex) when (request != null && (ex.StatusCode == 400 || ex.StatusCode == 422))
            {
                if (!MentionsEffort(ex.Message))
                    throw new AgentException(ex.Message + "\n" + Loc.F("The request carried effort “{0}”. If it caused the error, choose “Auto” in the effort list under the input box.", ReasoningEffort.Title(request.Value)), ex.Fatal, ex, ex.StatusCode);
                _effortRejected = true;
                _log?.Invoke("effort-rejected", new { model = _model, effort = request.Value, status = ex.StatusCode });
                _sink.Notice(Loc.F("Model “{0}” did not accept effort “{1}”, so the answer was requested without it. It will not be sent again in this chat.", _model, ReasoningEffort.Title(request.Value)));
                _effortDropped?.Invoke();
                return await _client.CompleteAsync(_model, messages, tools, _sink.AssistantText, _sink.AssistantThought, cancellation, null).ConfigureAwait(false);
            }
        }

        private static bool MentionsEffort(string message) =>
            message != null && (message.IndexOf("reasoning", StringComparison.OrdinalIgnoreCase) >= 0
                                || message.IndexOf("effort", StringComparison.OrdinalIgnoreCase) >= 0
                                || message.IndexOf("thinking", StringComparison.OrdinalIgnoreCase) >= 0);

        /// <summary>Throws away an unfinished turn: tool calls without results would break the next request.</summary>
        private void RollBack(int startCount, string userText, string assistantNote)
        {
            lock (_gate)
            {
                while (_history.Count > startCount)
                    _history.RemoveAt(_history.Count - 1);
                if (userText != null)
                {
                    _history.Add(Message("user", userText));
                    _history.Add(Message("assistant", assistantNote));
                }
            }
        }

        private async Task<string> RunToolAsync(string id, ModelToolCall call, List<ToolImage> images, CancellationToken cancellation)
        {
            var title = _toolLabel + ": " + call.Name;
            _sink.ToolActivity(id, title, "in_progress");

            JObject arguments;
            try
            {
                arguments = string.IsNullOrWhiteSpace(call.Arguments) ? new JObject() : JObject.Parse(call.Arguments);
            }
            catch (JsonException)
            {
                _sink.ToolActivity(id, title, "failed");
                return "Error: the tool arguments are not valid JSON. Repeat the call with correct arguments.";
            }

            var described = (_tools as IToolDescriber)?.Describe(call.Name, arguments);
            if (!string.IsNullOrWhiteSpace(described))
            {
                title = described.Length > 160 ? described.Substring(0, 160) + "…" : described;
                _sink.ToolActivity(id, title, "in_progress");
            }

            McpToolResult result;
            var timer = Stopwatch.StartNew();
            try
            {
                result = await _tools.CallAsync(call.Name, arguments, cancellation).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _log?.Invoke("tool-exception", new { call.Name, ex.Message });
                _sink.ToolActivity(id, title, "failed");
                return "Tool error " + call.Name + ": " + ex.Message;
            }

            _sink.ToolActivity(id, title, result.IsDeclined ? "declined" : result.IsError ? "failed" : "completed");
            var text = result.Text ?? "";
            if (result.Images.Count > 0)
            {
                if (_imagesRejected)
                    text += "\n[Images: " + result.Images.Count + ", but this model does not accept them: tell the user what can be done without an image, or suggest choosing a model that supports images.]";
                else
                {
                    images.AddRange(result.Images);
                    text += "\n[Images: " + result.Images.Count + ", they are passed in the next message.]";
                }
            }
            _log?.Invoke("tool-call", new { tool = call.Name, ms = timer.ElapsedMilliseconds, resultChars = text.Length, images = result.Images.Count, error = result.IsError, declined = result.IsDeclined });
            return text.Length <= MaxToolResultChars
                ? text
                : text.Substring(0, MaxToolResultChars) + "\n…[answer truncated: showing " + MaxToolResultChars + " of " + text.Length + " characters; narrow the request]";
        }

        private List<JObject> BuildRequest(IReadOnlyList<McpToolDefinition> definitions, bool isGoal)
        {
            var messages = new List<JObject>();
            var system = (_systemPrompt ?? "").TrimEnd();
            // What the connected servers say about their own tools is known only after the start, so it is added here and not in the host's prompt.
            var notes = (_tools as IPromptNoteSource)?.PromptNotes();
            if (!string.IsNullOrWhiteSpace(notes))
                system += "\n\n" + notes.Trim();
            system += "\n\n" + ModeNote(definitions, _autoApprove?.Invoke() ?? false);
            if (isGoal)
                system += "\n\n" + ChatGoal.Instructions;
            messages.Add(Message("system", system.Trim()));
            lock (_gate)
            {
                PruneImages();
                messages.AddRange(_history.Select(ForProvider));
            }
            return messages;
        }

        // ---- images in the context ----

        private static bool IsImageMessage(JObject message) => message[ImageMarker] != null;

        private static bool HasImages(IEnumerable<JObject> messages) => messages.Any(m => m["content"] is JArray);

        /// <summary>A message with images: role user (all providers accept that); the _img mark is only for us and does not go to the provider.</summary>
        private static JObject ImageMessage(IReadOnlyList<ToolImage> images)
        {
            var caption = string.Join("; ", images.Select(i => i.Caption).Where(c => !string.IsNullOrWhiteSpace(c)));
            var text = "Images from tool results" + (caption.Length > 0 ? " (" + caption + ")" : "") + ". This is not a message from the user.";
            return new JObject { ["role"] = "user", ["content"] = ImageParts(text, images), [ImageMarker] = true };
        }

        private static JArray ImageParts(string text, IReadOnlyList<ToolImage> images)
        {
            var parts = new JArray(new JObject { ["type"] = "text", ["text"] = text });
            foreach (var image in images)
                parts.Add(new JObject { ["type"] = "image_url", ["image_url"] = new JObject { ["url"] = "data:" + image.MimeType + ";base64," + Convert.ToBase64String(image.Data) } });
            return parts;
        }

        private static JObject WithoutImages(JObject message)
        {
            if (IsImageMessage(message))
                return ImageStubMessage();
            message["content"] = (string)message["content"][0]["text"] + ChatPrompt.NoImages;
            return message;
        }

        private static JObject ImageStubMessage() => new JObject { ["role"] = "user", ["content"] = ImageStub, [ImageMarker] = true };

        /// <summary>Keeps images only in the latest messages: the others are replaced with a placeholder.</summary>
        private void PruneImages()
        {
            var kept = 0;
            for (var i = _history.Count - 1; i >= 0; i--)
            {
                if (!(_history[i]["content"] is JArray))
                    continue;
                if (++kept > MaxImageMessages)
                    _history[i] = WithoutImages(_history[i]);
            }
        }

        private void DropImages()
        {
            lock (_gate)
            {
                for (var i = 0; i < _history.Count; i++)
                {
                    if (_history[i]["content"] is JArray)
                        _history[i] = WithoutImages(_history[i]);
                }
            }
        }

        private static JObject ForProvider(JObject message)
        {
            if (message["_attachment"] == null && message[ImageMarker] == null)
                return message;
            var clone = (JObject)message.DeepClone();
            clone.Remove(ImageMarker);
            clone.Remove("_attachment");
            return clone;
        }

        /// <summary>
        /// What can be changed right now. The write mode is switched in the middle of a chat, and the model, going by earlier answers, keeps assuming
        /// writing is off (or on): the current list of change tools is reported in every request.
        /// </summary>
        public static string ModeNote(IReadOnlyList<McpToolDefinition> definitions, bool autoApprove = false)
        {
            var writers = definitions.Where(t => !t.ReadOnly).Select(t => t.Name).ToList();
            if (writers.Count > 0 && autoApprove)
                return "Writing without confirmations is on now: you have the change tools (" + string.Join(", ", writers) + "), and changes are made at once, without cards (the application still confirms dangerous actions with a card). Act carefully: change only what the user asked for, and before a bulk change briefly describe what you are about to do. If writing was unavailable earlier in the conversation, go by this list, not by the earlier answers.";
            return writers.Count > 0
                ? "Writing is on now: you have the change tools (" + string.Join(", ", writers) + "). The user confirms every change with a card. If writing was unavailable earlier in the conversation, go by this list, not by the earlier answers."
                : "The mode is Read only now: there are no change tools. If the user asks for a change, ask them to turn on writing in the Mode list under the input box. If writing was on earlier in the conversation, go by this, not by the earlier answers.";
        }

        /// <summary>
        /// Keeps the history within ContextLimitChars: first it clears old tool results,
        /// then it drops the oldest turns whole. The last turn is not touched.
        /// </summary>
        private void TrimHistory()
        {
            var limit = Math.Max(20000, _settings.ContextLimitChars);
            lock (_gate)
            {
                if (SizeOf(_history) <= limit)
                    return;

                var lastUser = LastUserIndex();
                for (var i = 0; i < lastUser && SizeOf(_history) > limit; i++)
                {
                    if ((string)_history[i]["role"] == "tool" && ((string)_history[i]["content"] ?? "").Length > TrimmedStub.Length)
                        _history[i]["content"] = TrimmedStub;
                }

                while (SizeOf(_history) > limit)
                {
                    lastUser = LastUserIndex();
                    var next = NextUserIndex(1);
                    if (next < 0 || next > lastUser)
                        break; // only the last turn is left
                    _history.RemoveRange(0, next);
                    _log?.Invoke("history-trimmed", new { removed = next });
                }
            }
        }

        private int LastUserIndex()
        {
            for (var i = _history.Count - 1; i >= 0; i--)
            {
                if ((string)_history[i]["role"] == "user" && !IsImageMessage(_history[i]))
                    return i;
            }
            return 0;
        }

        private int NextUserIndex(int from)
        {
            for (var i = from; i < _history.Count; i++)
            {
                if ((string)_history[i]["role"] == "user" && !IsImageMessage(_history[i]))
                    return i;
            }
            return -1;
        }

        private static long SizeOf(IEnumerable<JObject> messages) =>
            messages.Sum(m => ContentChars(m["content"]) + (m["tool_calls"]?.ToString(Formatting.None).Length ?? 0) + ((string)m["reasoning_content"] ?? "").Length + 20);

        /// <summary>Size of the content in characters; an image counts as a nominal cost, not as the length of its base64.</summary>
        private static long ContentChars(JToken content)
        {
            if (content is JArray parts)
                return parts.OfType<JObject>().Sum(p => (string)p["type"] == "image_url" ? ImageCostChars : ((string)p["text"] ?? "").Length);
            return ((string)content ?? "").Length;
        }

        private static JObject Message(string role, string content) => new JObject { ["role"] = role, ["content"] = content };

        private static string CallId(ModelToolCall call, int round, int index) =>
            string.IsNullOrEmpty(call.Id) ? "call_" + round + "_" + index : call.Id;

        private static string StopReason(string finish)
        {
            switch (finish)
            {
                case "length": return "max_tokens";
                case "content_filter": return "refusal";
                default: return "end_turn";
            }
        }

        private static JObject ToOpenAiTool(McpToolDefinition tool) => new JObject
        {
            ["type"] = "function",
            ["function"] = new JObject
            {
                ["name"] = tool.Name,
                ["description"] = tool.Description,
                ["parameters"] = tool.InputSchema.DeepClone(),
            },
        };
    }
}
