using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Acp;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.Localization;
using NetIntelligentChat.Core.Rpc;

namespace NetIntelligentChat.Core.Claude
{
    /// <summary>
    /// A conversation with the <c>claude</c> program installed on the computer. The program is started as it is, with the sign-in the user made in it: the chat
    /// neither reads nor passes on an account token. Its own tools are off (see <see cref="ClaudeProfile"/>); it gets the application's tools through the bridge.
    /// </summary>
    public sealed class ClaudeAgentConnection : IAttachmentAgent, IEngineControls
    {
        private const string Allow = "allow";
        private const string Reject = "reject";
        private static readonly TimeSpan LimitsTimeout = TimeSpan.FromSeconds(20);
        private static readonly TimeSpan LimitsPause = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan LimitsAge = TimeSpan.FromMinutes(5);

        private readonly EngineLaunch _launch;
        private readonly AcpConnectionOptions _options;
        private readonly IChatSink _sink;
        private readonly Action<string, object> _log;
        private readonly object _gate = new object();
        private readonly string _toolPrefix;
        private readonly HashSet<string> _readTools;
        private readonly EngineStateHolder _state;

        private string _model; // the user's choice, also for the next start
        private string _effort;
        private DateTime _limitsAsked;
        private EngineProcess _engine;
        private ClaudeStream _stream;
        private Turn _turn;
        private string _secret;
        private bool _ready;
        private bool _hadEngineBefore;
        private bool _toolsReported;
        private int _stops; // how many times Stop was called: a start that was overtaken by one must not leave its program running

        /// <summary>One answer being received.</summary>
        private sealed class Turn
        {
            public readonly TaskCompletionSource<JObject> Result = new TaskCompletionSource<JObject>(TaskCreationOptions.RunContinuationsAsynchronously);

            /// <summary>Messages whose text has already come in pieces: the complete message that follows repeats it.</summary>
            public readonly HashSet<string> Streamed = new HashSet<string>(StringComparer.Ordinal);

            /// <summary>Tool calls the user refused on a card of the chat.</summary>
            public readonly HashSet<string> Refused = new HashSet<string>(StringComparer.Ordinal);

            public volatile bool Interrupted;
            public string FailureKind;
        }

        public ClaudeAgentConnection(EngineLaunch launch, AcpConnectionOptions options, IChatSink sink, Action<string, object> log = null)
        {
            _launch = launch ?? throw new ArgumentNullException(nameof(launch));
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _sink = sink ?? throw new ArgumentNullException(nameof(sink));
            _log = log;
            _toolPrefix = ClaudeProfile.ToolPrefix(options.ToolServerName);
            _readTools = new HashSet<string>(options.ReadTools ?? new string[0], StringComparer.Ordinal);
            _model = Clean(options.ModelId);
            _effort = Clean(options.EffortId);
            _state = new EngineStateHolder(options.Known, () => StateChanged?.Invoke());
            _state.Update(ShowChoice);
        }

        public string DisplayName => _launch.DisplayName;

        public EngineState State => _state.Current;

        public event Action StateChanged;

        public bool IsStarted
        {
            get
            {
                lock (_gate)
                    return _ready && _engine != null && !_engine.HasExited;
            }
        }

        /// <summary>The program never opens a sign-in by itself, so both starts are the same.</summary>
        public Task PrepareAsync(CancellationToken cancellation) => StartAsync(cancellation);

        public async Task StartAsync(CancellationToken cancellation)
        {
            var restarted = _hadEngineBefore;
            Stop();
            try
            {
                await StartEngineAsync(cancellation).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException || ex is AgentException)
            {
                Stop();
                throw;
            }
            catch (Exception ex) when (ex is IOException || ex is System.ComponentModel.Win32Exception)
            {
                var detail = ex is PeerClosedException ? await FinalDiagnosticsAsync().ConfigureAwait(false) : Diagnostics();
                Stop();
                throw new AgentException(EngineHints.Add(Loc.F("Could not start the engine: {0}", ex.Message) + Tail(detail), detail), true, ex);
            }

            _hadEngineBefore = true;
            if (restarted)
                _sink.Notice(Loc.T("The engine was restarted: the earlier conversation context is lost."));
        }

        private async Task StartEngineAsync(CancellationToken cancellation)
        {
            // Issued before the start: the program connects to the bridge by itself and takes both values from its environment, so neither is written to disk.
            var secret = _options.Secrets.Issue();
            int stops;
            lock (_gate)
            {
                _secret = secret;
                stops = _stops;
            }
            var launch = new EngineLaunch
            {
                DisplayName = _launch.DisplayName,
                FileName = _launch.FileName,
                Arguments = _launch.Arguments,
                WorkingDirectory = _launch.WorkingDirectory,
                Environment = new Dictionary<string, string>(_launch.Environment)
                {
                    [ClaudeProfile.PipeVariable] = _options.PipeName,
                    [ClaudeProfile.SecretVariable] = secret,
                },
            };

            _log?.Invoke("engine-start", new { _launch.DisplayName, _launch.FileName, _launch.Arguments });
            var engine = EngineProcess.Start(launch);
            _log?.Invoke("engine-process", new { engine.Id });
            engine.StderrLine += line => _log?.Invoke("engine-stderr", line);
            engine.Exited += (s, e) => _log?.Invoke("engine-exit", null);

            var stream = new ClaudeStream(engine.Output, engine.Input)
            {
                OnNoise = line => _log?.Invoke("engine-noise", line),
                OnMessage = OnMessage,
                OnPermission = OnPermissionAsync,
            };
            bool stopped;
            lock (_gate)
            {
                stopped = stops != _stops;
                if (!stopped)
                {
                    _engine = engine;
                    _stream = stream;
                    _toolsReported = false;
                }
            }
            if (stopped)
            {
                stream.Dispose();
                engine.Dispose();
                throw new OperationCanceledException();
            }
            stream.Start();

            var info = ClaudeInfo.Parse(await stream.InitializeAsync(cancellation).ConfigureAwait(false));
            _log?.Invoke("engine-ready", new { info.Version, info.SignedIn, key = info.KeySource != null });
            if (!info.SignedIn)
                throw new AgentException(NeedsSignIn(), true);
            _state.Update(state =>
            {
                state.Version = info.Version;
                if (info.Models.Length != 0)
                {
                    state.Models = info.Models.Select(m => m.ToEngineModel()).ToArray();
                    state.DefaultModelId = ClaudeInfo.DefaultModel(info.Models.Select(m => m.Id));
                }
                ShowChoice(state);
            });
            _options.RememberModels?.Invoke(info.Models);
            await ReapplyChoiceAsync(stream, cancellation).ConfigureAwait(false);
            lock (_gate)
            {
                _ready = ReferenceEquals(_stream, stream);
                _limitsAsked = default(DateTime);
            }
            _ = RefreshLimitsAsync(CancellationToken.None);
        }

        // ---- model, effort and limits ----

        private static string Clean(string id) => string.IsNullOrWhiteSpace(id) || id.Trim() == ClaudeInfo.Default ? "" : id.Trim();

        private void ShowChoice(EngineState state)
        {
            state.ChosenModelId = _model;
            state.ModelId = _model.Length == 0 ? state.DefaultModelId : _model;
            state.EffortId = _effort.Length == 0 ? null : _effort;
        }

        /// <summary>The program is started with the choice the connection was created with; what was chosen since then has to be told again.</summary>
        private async Task ReapplyChoiceAsync(ClaudeStream stream, CancellationToken cancellation)
        {
            var model = _model;
            var effort = _effort;
            _model = Clean(_options.ModelId);
            _effort = Clean(_options.EffortId);
            try
            {
                try
                {
                    await ApplyAsync(stream, model, _effort, cancellation).ConfigureAwait(false);
                }
                catch (ClaudeControlException ex)
                {
                    _log?.Invoke("engine-choice-failed", new { model, ex.Message });
                    _sink.Notice(Loc.F("The engine did not accept the model choice: {0}", ex.Message));
                }
                try
                {
                    await ApplyAsync(stream, _model, effort, cancellation).ConfigureAwait(false); // also when the model was refused
                }
                catch (ClaudeControlException ex)
                {
                    _log?.Invoke("engine-choice-failed", new { effort, ex.Message });
                    _sink.Notice(Loc.F("The engine did not accept the reasoning effort “{0}”, the default one is used.", effort));
                }
            }
            catch
            {
                _model = model; // the start itself failed: the next one has to apply the choice again
                _effort = effort;
                throw;
            }
            finally
            {
                _state.Update(ShowChoice);
            }
        }

        /// <summary>Each part is remembered as soon as the program has accepted it, so a refusal of the second one leaves the true state.</summary>
        private async Task ApplyAsync(ClaudeStream stream, string model, string effort, CancellationToken cancellation)
        {
            if (model != _model)
            {
                await stream.SetModelAsync(model.Length == 0 ? ClaudeInfo.Default : model, cancellation).ConfigureAwait(false);
                _model = model;
            }
            if (effort != _effort)
            {
                await stream.SetEffortAsync(effort.Length == 0 ? null : effort, cancellation).ConfigureAwait(false);
                _effort = effort;
            }
        }

        public async Task<bool> ChooseAsync(string modelId, string effortId, CancellationToken cancellation)
        {
            var model = Clean(modelId);
            var effort = Clean(effortId);
            if (effort.Length != 0 && State.FindModel(model)?.Efforts?.All(e => e.Id != effort) == true)
                effort = ""; // the program would drop it without a word
            ClaudeStream stream;
            lock (_gate)
                stream = _ready ? _stream : null;
            if (stream != null)
            {
                try
                {
                    await ApplyAsync(stream, model, effort, cancellation).ConfigureAwait(false);
                }
                catch (ClaudeControlException ex)
                {
                    _log?.Invoke("engine-choice-failed", new { model, effort, ex.Message });
                    _state.Update(ShowChoice);
                    if (ex.Unknown)
                        return false;
                    throw new AgentException(Loc.F("The engine did not accept the model choice: {0}", ex.Message), false, ex);
                }
                catch (PeerClosedException ex)
                {
                    _log?.Invoke("engine-choice-late", ex.Message); // the program is gone; the next message starts it with this choice
                }
            }
            _log?.Invoke("engine-choice", new { model, effort });
            _model = model;
            _effort = effort;
            _state.Update(ShowChoice);
            return true;
        }

        public async Task RefreshLimitsAsync(CancellationToken cancellation)
        {
            ClaudeStream stream;
            lock (_gate)
            {
                stream = _ready ? _stream : null;
                if (stream == null || !State.HasLimits || DateTime.UtcNow - _limitsAsked < LimitsPause)
                    return;
                _limitsAsked = DateTime.UtcNow;
            }
            try
            {
                using (var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
                {
                    limit.CancelAfter(LimitsTimeout);
                    var limits = ClaudeLimits.Read(await stream.GetUsageAsync(limit.Token).ConfigureAwait(false));
                    _state.Update(state =>
                    {
                        state.HasLimits = limits != null;
                        state.Limits = limits;
                        state.LimitsAt = DateTime.UtcNow;
                    });
                }
            }
            catch (ClaudeControlException ex)
            {
                _log?.Invoke("engine-limits-failed", ex.Message);
                if (ex.Unknown)
                    _state.Update(state => state.HasLimits = state.Limits != null);
            }
            catch (Exception ex) when (ex is IOException || ex is OperationCanceledException)
            {
                _log?.Invoke("engine-limits-failed", ex.Message);
            }
        }

        private void OnLimitsNews(JObject info)
        {
            var known = State.Limits;
            var merged = ClaudeLimits.Merge(known, info);
            if (ReferenceEquals(merged, known))
                return;
            _state.Update(state =>
            {
                state.HasLimits = true;
                state.Limits = merged;
                state.LimitsAt = state.LimitsAt ?? DateTime.UtcNow;
            });
        }

        private string NeedsSignIn() => Loc.F("{0} needs you to sign in first. Open the chat settings, choose this engine and press Sign in.", _launch.DisplayName);

        public Task<string> PromptAsync(string text, CancellationToken cancellation) => SendPromptAsync(new ChatPrompt(text), cancellation);

        public async Task<string> SendPromptAsync(ChatPrompt prompt, CancellationToken cancellation)
        {
            ClaudeStream stream;
            var turn = new Turn();
            lock (_gate)
            {
                stream = _ready ? _stream : null;
                _turn = stream == null ? null : turn;
            }
            if (stream == null)
                throw new AgentException(Loc.T("The engine is not running."), true);

            try
            {
                using (cancellation.Register(() => turn.Result.TrySetCanceled()))
                {
                    stream.SendUser(ClaudeTexts.Content(prompt.Text, prompt.Images));
                    await Task.WhenAny(turn.Result.Task, stream.Completion).ConfigureAwait(false);
                    if (!turn.Result.Task.IsCompleted)
                        throw new PeerClosedException("The connection was closed by the other side");
                    var end = ClaudeTurnResult.Parse(await turn.Result.Task.ConfigureAwait(false), turn.Interrupted);
                    if (end.Error != null || State.LimitsAt == null || DateTime.UtcNow - State.LimitsAt > LimitsAge)
                        _ = RefreshLimitsAsync(CancellationToken.None);
                    if (end.Error == null)
                        return end.StopReason;

                    _log?.Invoke("prompt-error", new { kind = turn.FailureKind, message = end.Error });
                    throw new AgentException(turn.FailureKind == ClaudeTexts.AuthenticationFailed
                        ? NeedsSignIn() + "\n" + end.Error
                        : EngineHints.Add(Loc.F("The engine returned an error: {0}", end.Error), end.Error), false);
                }
            }
            catch (OperationCanceledException)
            {
                // The program did not end the turn by itself. The rest of this answer would be taken for the next one, so the program is stopped; the next message starts it again.
                Stop();
                throw;
            }
            catch (PeerClosedException ex)
            {
                var detail = await FinalDiagnosticsAsync().ConfigureAwait(false);
                throw new AgentException(Loc.T("The engine exited during the answer.") + Tail(detail), true, ex);
            }
            finally
            {
                lock (_gate)
                {
                    if (ReferenceEquals(_turn, turn))
                        _turn = null;
                }
            }
        }

        public void Cancel()
        {
            ClaudeStream stream;
            Turn turn;
            lock (_gate)
            {
                stream = _stream;
                turn = _turn;
            }
            if (stream == null || turn == null)
                return;
            turn.Interrupted = true;
            _ = InterruptAsync(stream);
        }

        private async Task InterruptAsync(ClaudeStream stream)
        {
            try
            {
                await stream.InterruptAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (IOException ex)
            {
                _log?.Invoke("cancel-failed", ex.Message); // the session stops waiting by itself after its own limit
            }
        }

        private Task<string> FinalDiagnosticsAsync()
        {
            lock (_gate)
                return _engine?.FinalStderrAsync() ?? Task.FromResult("");
        }

        public string Diagnostics()
        {
            lock (_gate)
                return _engine?.RecentStderr() ?? "";
        }

        public void Stop()
        {
            EngineProcess engine;
            ClaudeStream stream;
            string secret;
            lock (_gate)
            {
                engine = _engine;
                stream = _stream;
                secret = _secret;
                _engine = null;
                _stream = null;
                _secret = null;
                _ready = false;
                _stops++;
            }
            if (secret != null)
                _options.Secrets.Revoke(secret);
            stream?.Dispose();
            engine?.Dispose();
        }

        public void Dispose() => Stop();

        private static string Tail(string text)
        {
            var lines = (text ?? "").Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToArray();
            return lines.Length == 0 ? "" : "\n" + string.Join("\n", lines.Skip(Math.Max(0, lines.Length - 6)));
        }

        // ---- events of the answer ----

        private void OnMessage(JObject message)
        {
            Turn turn;
            lock (_gate)
                turn = _turn;
            var type = ClaudeJson.Text(message["type"]);
            if (type == "system")
            {
                if (ClaudeJson.Text(message["subtype"]) == "init")
                    CheckTools(message["mcp_servers"] as JArray);
                return;
            }
            if (type == "rate_limit_event")
            {
                OnLimitsNews(message["rate_limit_info"] as JObject);
                return;
            }
            if (turn == null || ClaudeJson.Text(message["parent_tool_use_id"]) != null)
                return; // nothing is being answered, or the message belongs to a helper agent
            switch (type)
            {
                case "stream_event":
                    OnStreamEvent(turn, message["event"] as JObject ?? new JObject());
                    break;
                case "assistant":
                    OnAssistant(turn, message);
                    break;
                case "user":
                    OnToolResults(turn, message);
                    break;
                case "result":
                    turn.Result.TrySetResult(message);
                    break;
            }
        }

        private void OnStreamEvent(Turn turn, JObject streamed)
        {
            switch (ClaudeJson.Text(streamed["type"]))
            {
                case "message_start":
                    turn.Streamed.Add(ClaudeJson.Text((streamed["message"] as JObject)?["id"]) ?? "");
                    break;
                case "content_block_start":
                    var block = streamed["content_block"] as JObject;
                    if (ClaudeJson.Text(block?["type"]) == "tool_use")
                        ReportTool(block, "pending");
                    break;
                case "content_block_delta":
                    var delta = streamed["delta"] as JObject;
                    var kind = ClaudeJson.Text(delta?["type"]);
                    if (kind == "text_delta")
                        Show(ClaudeJson.Text(delta["text"]), _sink.AssistantText);
                    else if (kind == "thinking_delta")
                        Show(ClaudeJson.Text(delta["thinking"]), _sink.AssistantThought);
                    break;
            }
        }

        private void OnAssistant(Turn turn, JObject message)
        {
            var failure = ClaudeJson.Text(message["error"]);
            if (failure != null)
            {
                turn.FailureKind = failure; // the text comes again with the result, as an error
                return;
            }
            var body = message["message"] as JObject ?? new JObject();
            var streamed = turn.Streamed.Contains(ClaudeJson.Text(body["id"]) ?? "");
            foreach (var block in ClaudeJson.Blocks(body["content"]).OfType<JObject>())
            {
                var type = ClaudeJson.Text(block["type"]);
                if (type == "tool_use")
                    ReportTool(block, "in_progress");
                else if (type == "text" && !streamed)
                    Show(ClaudeJson.Text(block["text"]), _sink.AssistantText);
            }
        }

        private void OnToolResults(Turn turn, JObject message)
        {
            foreach (var block in ClaudeJson.Blocks((message["message"] as JObject)?["content"]).OfType<JObject>())
            {
                var id = ClaudeJson.Text(block["tool_use_id"]);
                if (ClaudeJson.Text(block["type"]) != "tool_result" || id == null)
                    continue;
                bool refused;
                lock (turn.Refused)
                    refused = turn.Refused.Contains(id);
                refused |= _options.TakeDeclined?.Invoke(id) == true;
                _sink.ToolActivity(id, null, refused ? "declined" : ClaudeJson.Flag(block["is_error"]) ? "failed" : "completed");
            }
        }

        private void ReportTool(JObject block, string status)
        {
            var id = ClaudeJson.Text(block["id"]);
            if (id != null)
                _sink.ToolActivity(id, LabelOf(ClaudeJson.Text(block["name"]), block["input"] as JObject ?? new JObject()), status);
        }

        private string LabelOf(string tool, JObject input)
        {
            var name = TitleOf(tool);
            if (_options.DescribeTool == null || name == tool)
                return name; // not a tool of the application
            try
            {
                return ChatTexts.ToolTitle(_options.DescribeTool(name, input)) ?? name;
            }
            catch (Exception ex)
            {
                // The label comes from the application's code; a mistake there must not end the answer.
                _log?.Invoke("tool-describe-failed", new { name, ex.Message });
                return name;
            }
        }

        private string TitleOf(string tool) =>
            tool != null && tool.StartsWith(_toolPrefix, StringComparison.Ordinal) ? tool.Substring(_toolPrefix.Length) : tool;

        private static void Show(string text, Action<string> show)
        {
            if (!string.IsNullOrEmpty(text))
                show(text);
        }

        /// <summary>The program works on without the bridge when it could not start it; the user has to know that the answers then come without the application's data.</summary>
        private void CheckTools(JArray servers)
        {
            var status = (servers ?? new JArray()).OfType<JObject>()
                .Where(s => ClaudeJson.Text(s["name"]) == _options.ToolServerName)
                .Select(s => ClaudeJson.Text(s["status"])).FirstOrDefault();
            if (status == "connected" || _toolsReported)
                return;
            _toolsReported = true;
            _log?.Invoke("engine-tools-missing", new { status });
            _sink.Notice(Loc.F("{0} could not connect to the application's tools: it answers without the application's data.", _launch.DisplayName));
        }

        // ---- permissions ----

        /// <summary>
        /// Every tool call of the program passes here. The application's tools run without another question: what they change is confirmed by the application's own
        /// card. With the double confirmation switched on the changing ones are asked first. Anything that is not a tool of the application is refused: such tools are switched off.
        /// </summary>
        private async Task<JObject> OnPermissionAsync(JObject request, CancellationToken cancellation)
        {
            var name = ClaudeJson.Text(request["tool_name"]) ?? "";
            var id = ClaudeJson.Text(request["tool_use_id"]);
            var input = request["input"];
            if (!name.StartsWith(_toolPrefix, StringComparison.Ordinal))
            {
                _log?.Invoke("permission-foreign", new { name });
                return ClaudeStream.Deny("Only the application's tools are available in this conversation.");
            }

            var title = TitleOf(name);
            if (!_options.AskAgentPermissions || _readTools.Contains(title))
                return ClaudeStream.Allow(input);

            _log?.Invoke("permission-request", new { title, id });
            var chosen = await _sink.AskPermissionAsync(new AcpPermissionRequest
            {
                ToolCallId = id,
                Title = title,
                RawInput = input?.ToString(Formatting.None),
                Options = new[]
                {
                    new AcpPermissionOption { OptionId = Allow, Name = Loc.T("Allow"), Kind = AcpAgentConnection.AllowOnce },
                    new AcpPermissionOption { OptionId = Reject, Name = Loc.T("Decline"), Kind = "reject_once" },
                },
            }, cancellation).ConfigureAwait(false);
            _log?.Invoke("permission-answer", new { id, chosen });
            if (chosen == Allow)
                return ClaudeStream.Allow(input);

            Turn turn;
            lock (_gate)
                turn = _turn;
            if (turn != null && id != null)
            {
                lock (turn.Refused)
                    turn.Refused.Add(id);
            }
            return ClaudeStream.Deny("The user declined this action.");
        }
    }
}
