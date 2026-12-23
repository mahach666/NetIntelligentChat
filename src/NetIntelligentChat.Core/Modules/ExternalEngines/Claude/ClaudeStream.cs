using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Rpc;

namespace NetIntelligentChat.Core.Claude
{
    /// <summary>The program answered a control request with an error.</summary>
    public sealed class ClaudeControlException : IOException
    {
        public ClaudeControlException(string message) : base(message)
        {
        }

        /// <summary>The program is older than the request: it does not know it at all.</summary>
        public bool Unknown => Message.StartsWith("Unsupported control request", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The line protocol of <c>claude -p --input-format stream-json --output-format stream-json</c>: one JSON object per line in both directions.
    /// User messages go in, events of the answer come out, and "control" messages carry requests both ways (start, interrupt, permission questions).
    /// </summary>
    public sealed class ClaudeStream : IDisposable
    {
        private readonly TextReader _input;
        private readonly TextWriter _output;
        private readonly object _writeGate = new object();
        private readonly ConcurrentDictionary<string, TaskCompletionSource<JObject>> _pending = new ConcurrentDictionary<string, TaskCompletionSource<JObject>>();
        private readonly ConcurrentDictionary<string, CancellationTokenSource> _questions = new ConcurrentDictionary<string, CancellationTokenSource>();
        private long _lastId;
        private int _closed;
        private Task _loop;

        public ClaudeStream(TextReader input, TextWriter output)
        {
            _input = input ?? throw new ArgumentNullException(nameof(input));
            _output = output ?? throw new ArgumentNullException(nameof(output));
        }

        /// <summary>An event of the conversation (system, stream_event, assistant, user, result). Called in order on the reading thread.</summary>
        public Action<JObject> OnMessage { get; set; }

        /// <summary>The program asks whether a tool may run (<c>can_use_tool</c>). The answer is the decision object. Null: everything is refused.</summary>
        public Func<JObject, CancellationToken, Task<JObject>> OnPermission { get; set; }

        /// <summary>A line that is not JSON, or a failure of a handler. For the log only.</summary>
        public Action<string> OnNoise { get; set; }

        /// <summary>Completes when the program closed its output.</summary>
        public Task Completion => _loop ?? Task.CompletedTask;

        public bool IsClosed => Volatile.Read(ref _closed) == 1;

        public void Start()
        {
            if (_loop != null)
                throw new InvalidOperationException("The exchange has already started");
            _loop = Task.Run(ReadLoopAsync);
        }

        /// <summary>The first request of every session: the program describes itself, its models and the account. It does not reach the model service.</summary>
        public Task<JObject> InitializeAsync(CancellationToken cancellation) =>
            RequestAsync(new JObject { ["subtype"] = "initialize", ["hooks"] = null }, cancellation);

        /// <summary>Stops the running answer; the program then ends the turn with a result.</summary>
        public Task<JObject> InterruptAsync(CancellationToken cancellation) =>
            RequestAsync(new JObject { ["subtype"] = "interrupt" }, cancellation);

        /// <summary>Changes the model of the running conversation. <c>default</c> returns to the program's own choice.</summary>
        public Task<JObject> SetModelAsync(string model, CancellationToken cancellation) =>
            RequestAsync(new JObject { ["subtype"] = "set_model", ["model"] = model }, cancellation);

        /// <summary>Changes the reasoning effort of the running conversation; null returns to the default of the model. The program does not report an unknown level.</summary>
        public Task<JObject> SetEffortAsync(string effort, CancellationToken cancellation) =>
            RequestAsync(new JObject { ["subtype"] = "apply_flag_settings", ["settings"] = new JObject { ["effortLevel"] = effort } }, cancellation);

        /// <summary>The limits of the account; the program asks its own service for them. Without <c>skip_behaviors</c> it would also read the user's other conversations.</summary>
        public Task<JObject> GetUsageAsync(CancellationToken cancellation) =>
            RequestAsync(new JObject { ["subtype"] = "get_usage", ["skip_behaviors"] = true }, cancellation);

        public void SendUser(JArray content) => Write(new JObject
        {
            ["type"] = "user",
            ["session_id"] = "",
            ["parent_tool_use_id"] = null,
            ["message"] = new JObject { ["role"] = "user", ["content"] = content },
        });

        private async Task<JObject> RequestAsync(JObject request, CancellationToken cancellation)
        {
            if (IsClosed)
                throw new PeerClosedException("The connection is closed");
            var id = "nic-" + Interlocked.Increment(ref _lastId);
            var answer = new TaskCompletionSource<JObject>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[id] = answer;
            using (cancellation.Register(() =>
            {
                if (_pending.TryRemove(id, out var removed))
                    removed.TrySetCanceled(cancellation);
            }))
            {
                try
                {
                    Write(new JObject { ["type"] = "control_request", ["request_id"] = id, ["request"] = request });
                }
                catch
                {
                    _pending.TryRemove(id, out _);
                    throw;
                }
                if (IsClosed && _pending.TryRemove(id, out var late))
                    late.TrySetException(Gone()); // closed between the check and the registration
                return await answer.Task.ConfigureAwait(false);
            }
        }

        private void Write(JObject message)
        {
            var line = message.ToString(Formatting.None);
            lock (_writeGate)
            {
                try
                {
                    _output.Write(line);
                    _output.Write('\n');
                    _output.Flush();
                }
                catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException)
                {
                    throw new PeerClosedException("The connection is closed: " + ex.Message);
                }
            }
        }

        private async Task ReadLoopAsync()
        {
            try
            {
                string line;
                while ((line = await _input.ReadLineAsync().ConfigureAwait(false)) != null)
                {
                    if (line.Length == 0)
                        continue;
                    JObject message;
                    try
                    {
                        message = JObject.Parse(line);
                    }
                    catch (JsonException)
                    {
                        OnNoise?.Invoke(line);
                        continue;
                    }
                    try
                    {
                        Dispatch(message);
                    }
                    catch (Exception ex)
                    {
                        OnNoise?.Invoke("Message handler error: " + ex.Message); // one odd message must not end the conversation
                    }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException || ex is InvalidOperationException)
            {
                // The stream is closed: a normal end.
            }
            finally
            {
                Interlocked.Exchange(ref _closed, 1);
                foreach (var key in _pending.Keys)
                {
                    if (_pending.TryRemove(key, out var waiting))
                        waiting.TrySetException(Gone());
                }
                CancelQuestions();
            }
        }

        private static PeerClosedException Gone() => new PeerClosedException("The connection was closed by the other side");

        private void Dispatch(JObject message)
        {
            switch (ClaudeJson.Text(message["type"]))
            {
                case "control_response":
                    var response = message["response"] as JObject ?? new JObject();
                    if (!_pending.TryRemove(ClaudeJson.Text(response["request_id"]) ?? "", out var waiting))
                        return;
                    if (ClaudeJson.Text(response["subtype"]) == "error")
                        waiting.TrySetException(new ClaudeControlException(ClaudeJson.Text(response["error"]) ?? "error"));
                    else
                        waiting.TrySetResult(response["response"] as JObject ?? new JObject());
                    return;
                case "control_request":
                    _ = Task.Run(() => AnswerAsync(message));
                    return;
                case "control_cancel_request":
                    if (_questions.TryGetValue(ClaudeJson.Text(message["request_id"]) ?? "", out var question))
                        Cancel(question);
                    return;
                default:
                    OnMessage?.Invoke(message);
                    return;
            }
        }

        private async Task AnswerAsync(JObject message)
        {
            var id = ClaudeJson.Text(message["request_id"]) ?? "";
            var request = message["request"] as JObject ?? new JObject();
            var response = new JObject { ["subtype"] = "success", ["request_id"] = id };
            var question = new CancellationTokenSource();
            _questions[id] = question;
            try
            {
                if (IsClosed)
                    return;
                if (ClaudeJson.Text(request["subtype"]) == "can_use_tool")
                {
                    response["response"] = OnPermission == null
                        ? Deny("Not allowed here.")
                        : await OnPermission(request, question.Token).ConfigureAwait(false);
                }
                else
                {
                    response["subtype"] = "error";
                    response["error"] = "Not supported by this client: " + request["subtype"];
                }
            }
            catch (Exception ex)
            {
                // An unanswered question would leave the turn hanging, and a failure must never turn into a permission.
                OnNoise?.Invoke("Permission handler error: " + ex.Message);
                response["response"] = Deny("The question could not be shown to the user.");
            }
            finally
            {
                _questions.TryRemove(id, out _);
            }

            if (question.IsCancellationRequested)
                return; // the program has withdrawn the question
            try
            {
                Write(new JObject { ["type"] = "control_response", ["response"] = response });
            }
            catch (PeerClosedException)
            {
                // The program is gone, there is nobody to answer.
            }
        }

        public static JObject Allow(JToken input) => new JObject { ["behavior"] = "allow", ["updatedInput"] = input as JObject ?? new JObject() };

        public static JObject Deny(string message) => new JObject { ["behavior"] = "deny", ["message"] = message };

        private void CancelQuestions()
        {
            foreach (var question in _questions.Values)
                Cancel(question);
        }

        private static void Cancel(CancellationTokenSource source)
        {
            try
            {
                source.Cancel();
            }
            catch (AggregateException)
            {
                // A failing callback of a card that is being closed changes nothing here.
            }
        }

        public void Dispose()
        {
            CancelQuestions();
            try
            {
                _output.Dispose(); // the program ends by itself when its input is closed
            }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException)
            {
            }
        }
    }

    /// <summary>Reading of loosely typed messages: a field of an unexpected type counts as absent instead of throwing.</summary>
    internal static class ClaudeJson
    {
        public static string Text(JToken token) => token != null && token.Type == JTokenType.String ? (string)token : null;

        public static bool Flag(JToken token) => token != null && token.Type == JTokenType.Boolean && (bool)token;

        /// <summary>The text of a content field: a plain string or the text blocks of a list.</summary>
        public static JArray Blocks(JToken content)
        {
            if (content is JArray list)
                return list;
            var text = Text(content);
            return text == null ? new JArray() : new JArray(new JObject { ["type"] = "text", ["text"] = text });
        }
    }
}