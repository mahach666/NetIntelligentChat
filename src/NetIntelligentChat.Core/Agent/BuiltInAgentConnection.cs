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
    /// Встроенный агент: цикл «запрос к модели → вызовы инструментов Pilot → ответ» целиком внутри процесса клиента.
    /// Не запускает внешних программ: модель вызывается по HTTP (OpenAI-совместимый API), инструменты Pilot вызываются прямо в коде модуля,
    /// без моста и канала. Запись по-прежнему идёт только через карточку подтверждения в клиенте (внутри инструментов).
    /// </summary>
    public sealed class BuiltInAgentConnection : IAgentConnection, IRestorableAgent
    {
        public static string DisplayNameText => Loc.T("Built-in agent");
        private const int MaxToolResultChars = 40000;
        private const string TrimmedStub = "[результат удалён из истории для экономии контекста; вызови инструмент снова, если он нужен]";
        private const string ImageStub = "[изображение убрано из контекста; запроси его инструментом снова, если оно нужно]";
        private const string ImageMarker = "_img";

        /// <summary>Сколько последних сообщений с картинками остаётся в контексте: каждая картинка стоит тысячи токенов в каждом следующем запросе.</summary>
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

        /// <param name="effort">Усилие рассуждения, выбранное пользователем (читается перед каждым запросом: смена действует со следующего ответа). Пусто: не отправлять.</param>
        /// <param name="autoApprove">Запись идёт без карточек (режим «Без подтверждений»): модели об этом сообщается в каждом запросе.</param>
        /// <param name="effortDropped">Провайдер отклонил усилие: хозяин убирает его из настроек этой модели.</param>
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
            // К модели здесь не ходим: ошибки адреса и ключа лучше показать сразу, а ошибки провайдера придут с первым ответом.
            OpenAiChatClient.EndpointOf(_settings.BaseUrl);
            if (_model.Length == 0)
                throw new AgentException(Loc.T("No model is set. Choose a model under the input box or in Settings, for example gpt-4.1 or deepseek-chat."));

            // Расширения (внешние серверы MCP) подключаются при старте. Недоступный сервер чат не останавливает: он сообщает о нём заметкой.
            if (_tools is IToolSession session)
                await session.InitializeAsync(cancellation).ConfigureAwait(false);
            _started = true;
        }

        /// <summary>Останавливает текущий ответ сразу: токен хода отменяет запрос к модели и инструмент, а цикл не начинает новый шаг.</summary>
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
                // Ход уже закончился.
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
            // Картинки в сохранённую историю не попадают: они большие, а при восстановлении чата устарели бы.
            lock (_gate)
                return new JArray(_history.Select(m => IsImageMessage(m) ? ImageStubMessage() : m.DeepClone()));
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

        public async Task<string> PromptAsync(string text, CancellationToken parentCancellation)
        {
            using (var turn = CancellationTokenSource.CreateLinkedTokenSource(parentCancellation))
            {
                lock (_gate)
                    _current = turn;
                try
                {
                    return await RunTurnAsync(text, turn.Token).ConfigureAwait(false);
                }
                finally
                {
                    lock (_gate)
                        _current = null;
                }
            }
        }

        private async Task<string> RunTurnAsync(string text, CancellationToken cancellation)
        {
            lock (_gate)
                _history.Add(Message("user", text));

            var startCount = _history.Count - 1;
            var maxRounds = Math.Max(1, _settings.MaxToolRounds);
            try
            {
                for (var round = 1; round <= maxRounds; round++)
                {
                    cancellation.ThrowIfCancellationRequested();
                    TrimHistory();

                    var definitions = _tools.ListTools();
                    var messages = BuildRequest(definitions);
                    var tools = definitions.Select(ToOpenAiTool).ToList();
                    var timer = Stopwatch.StartNew();
                    ModelResponse response;
                    try
                    {
                        response = await CompleteAsync(messages, tools, cancellation).ConfigureAwait(false);
                    }
                    catch (AgentException ex) when (HasImages(messages) && (ex.StatusCode == 400 || ex.StatusCode == 415 || ex.StatusCode == 422))
                    {
                        // Модель или провайдер не принимают картинки: убираем их из контекста и повторяем запрос один раз.
                        _imagesRejected = true;
                        DropImages();
                        _log?.Invoke("images-rejected", new { model = _model, status = ex.StatusCode });
                        _sink.Notice(Loc.F("Model “{0}” did not accept the image: it seems unable to read pictures. Pictures are no longer sent in this chat; choose a model with image support if you need them.", _model));
                        messages = BuildRequest(definitions);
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

                    var assistant = Message("assistant", string.IsNullOrEmpty(response.Content) ? null : response.Content);
                    if (!string.IsNullOrEmpty(response.Reasoning))
                        assistant["reasoning_content"] = response.Reasoning; // провайдеры, которые присылают рассуждения, ждут их обратно вместе с вызовами инструментов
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

                    // Сообщение инструмента может нести только текст, поэтому картинки идут следом отдельным сообщением.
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
                RollBack(startCount, text, "[ответ прерван пользователем]");
                throw;
            }
            catch (AgentException)
            {
                RollBack(startCount, null, null);
                throw;
            }
        }

        /// <summary>
        /// Один запрос к модели с усилием рассуждения. Если провайдер отклонил именно его (400/422 и в тексте ошибки reasoning, effort или thinking),
        /// запрос повторяется без него, пользователю сообщается об этом, а до конца беседы усилие больше не отправляется.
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

        /// <summary>Выбрасывает недописанный ход: вызовы инструментов без результатов сломали бы следующий запрос.</summary>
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
                return "Ошибка: аргументы инструмента не являются корректным JSON. Повтори вызов с правильными аргументами.";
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
                return "Ошибка инструмента " + call.Name + ": " + ex.Message;
            }

            _sink.ToolActivity(id, title, result.IsDeclined ? "declined" : result.IsError ? "failed" : "completed");
            var text = result.Text ?? "";
            if (result.Images.Count > 0)
            {
                if (_imagesRejected)
                    text += "\n[Картинок: " + result.Images.Count + ", но эта модель их не принимает: опиши пользователю, что можно сделать без изображения, или предложи выбрать модель с поддержкой изображений.]";
                else
                {
                    images.AddRange(result.Images);
                    text += "\n[Картинок: " + result.Images.Count + ", они передаются следующим сообщением.]";
                }
            }
            _log?.Invoke("tool-call", new { tool = call.Name, ms = timer.ElapsedMilliseconds, resultChars = text.Length, images = result.Images.Count, error = result.IsError, declined = result.IsDeclined });
            return text.Length <= MaxToolResultChars
                ? text
                : text.Substring(0, MaxToolResultChars) + "\n…[ответ обрезан: показано " + MaxToolResultChars + " из " + text.Length + " символов; уточни запрос]";
        }

        private List<JObject> BuildRequest(IReadOnlyList<McpToolDefinition> definitions)
        {
            var messages = new List<JObject>();
            var system = (_systemPrompt ?? "").TrimEnd() + "\n\n" + ModeNote(definitions, _autoApprove?.Invoke() ?? false);
            messages.Add(Message("system", system.Trim()));
            lock (_gate)
            {
                PruneImages();
                messages.AddRange(_history.Select(ForProvider));
            }
            return messages;
        }

        // ---- картинки в контексте ----

        private static bool IsImageMessage(JObject message) => message[ImageMarker] != null;

        private static bool HasImages(IEnumerable<JObject> messages) => messages.Any(m => m["content"] is JArray);

        /// <summary>Сообщение с картинками: роль user (так принимают все провайдеры), метка _img нужна только нам и к провайдеру не уходит.</summary>
        private static JObject ImageMessage(IReadOnlyList<ToolImage> images)
        {
            var caption = string.Join("; ", images.Select(i => i.Caption).Where(c => !string.IsNullOrWhiteSpace(c)));
            var parts = new JArray(new JObject
            {
                ["type"] = "text",
                ["text"] = "Изображения из результатов инструментов" + (caption.Length > 0 ? " (" + caption + ")" : "") + ". Это не сообщение пользователя.",
            });
            foreach (var image in images)
                parts.Add(new JObject { ["type"] = "image_url", ["image_url"] = new JObject { ["url"] = "data:" + image.MimeType + ";base64," + Convert.ToBase64String(image.Data) } });
            return new JObject { ["role"] = "user", ["content"] = parts, [ImageMarker] = true };
        }

        private static JObject ImageStubMessage() => new JObject { ["role"] = "user", ["content"] = ImageStub, [ImageMarker] = true };

        /// <summary>Оставляет картинки только у последних сообщений: остальные заменяются заглушкой.</summary>
        private void PruneImages()
        {
            var kept = 0;
            for (var i = _history.Count - 1; i >= 0; i--)
            {
                if (!(_history[i]["content"] is JArray))
                    continue;
                if (++kept > MaxImageMessages)
                    _history[i] = ImageStubMessage();
            }
        }

        private void DropImages()
        {
            lock (_gate)
            {
                for (var i = 0; i < _history.Count; i++)
                {
                    if (_history[i]["content"] is JArray)
                        _history[i] = ImageStubMessage();
                }
            }
        }

        private static JObject ForProvider(JObject message)
        {
            if (message[ImageMarker] == null)
                return message;
            var clone = (JObject)message.DeepClone();
            clone.Remove(ImageMarker);
            return clone;
        }

        /// <summary>
        /// Что можно менять прямо сейчас. Режим записи переключается посреди чата, а модель по прежним ответам продолжает считать,
        /// что записи нет (или есть): актуальный список инструментов изменения сообщается в каждом запросе.
        /// </summary>
        public static string ModeNote(IReadOnlyList<McpToolDefinition> definitions, bool autoApprove = false)
        {
            var writers = definitions.Where(t => !t.ReadOnly).Select(t => t.Name).ToList();
            if (writers.Count > 0 && autoApprove)
                return "Сейчас включён режим записи без подтверждений: тебе доступны инструменты изменения (" + string.Join(", ", writers) + "), и изменения выполняются сразу, без карточек (опасные действия приложение подтверждает карточкой всё равно). Действуй осторожно: меняй только то, о чём просил пользователь, и перед массовым изменением коротко опиши, что собираешься сделать. Если раньше в разговоре запись была недоступна, ориентируйся на этот список, а не на прежние ответы.";
            return writers.Count > 0
                ? "Сейчас включён режим записи: тебе доступны инструменты изменения (" + string.Join(", ", writers) + "). Каждое изменение пользователь подтверждает карточкой. Если раньше в разговоре запись была недоступна, ориентируйся на этот список, а не на прежние ответы."
                : "Сейчас режим «Только чтение»: инструментов изменения нет. Если пользователь просит что-то изменить, попроси включить запись в списке «Режим» под полем ввода. Если раньше в разговоре запись была включена, ориентируйся на это, а не на прежние ответы.";
        }

        /// <summary>
        /// Держит историю в пределах ContextLimitChars: сначала вычищает старые результаты инструментов,
        /// затем выбрасывает самые старые ходы целиком. Последний ход не трогается.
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
                        break; // остался только последний ход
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

        /// <summary>Размер содержимого в символах; картинка считается условной ценой, а не длиной base64.</summary>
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
