using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NetIntelligentChat.Core.Localization;

namespace NetIntelligentChat.Core.Chat
{
    public enum ChatState
    {
        /// <summary>The agent is not started. It starts on the first message.</summary>
        Idle,
        Starting,
        Ready,
        /// <summary>The agent is answering.</summary>
        Busy,
        /// <summary>The agent did not start or the connection was lost. The next message tries again.</summary>
        Failed,
        Stopped,
    }

    /// <summary>What the chat shows to the user. Methods are called from background threads; the interface switches to its own thread itself.</summary>
    public interface IChatSink
    {
        void StateChanged(ChatState state, string detail);
        void AssistantText(string chunk);
        void AssistantThought(string chunk);

        /// <summary>A tool call by the agent: the start and status updates (pending, in_progress, completed, failed) with the same id.</summary>
        void ToolActivity(string id, string title, string status);

        void TurnFinished(string stopReason);
        void Error(string message);
        void Notice(string message);

        /// <summary>An external engine asks for permission. Return the optionId of the chosen option, or null (cancel).</summary>
        Task<string> AskPermissionAsync(AcpPermissionRequest request, CancellationToken cancellation);
    }

    /// <summary>
    /// One conversation with an agent: tracks the state, lets messages through one at a time, reports errors.
    /// The agent itself (built-in or an external engine) is hidden behind <see cref="IAgentConnection"/>.
    /// </summary>
    public sealed class ChatSession : IDisposable
    {
        private readonly IAgentConnection _agent;
        private readonly IChatSink _sink;
        private readonly Action<string, object> _log;
        private readonly TimeSpan _startTimeout;
        private readonly SemaphoreSlim _turn = new SemaphoreSlim(1, 1);
        private readonly CancellationTokenSource _lifetime = new CancellationTokenSource();
        private readonly object _gate = new object();

        private CancellationTokenSource _turnCancellation;
        private CancellationTokenSource _startCancellation; // while a message waits for the start of the agent
        private bool _startStopped; // the user pressed Stop during that start
        private int _disposed;
        private ChatState _state = ChatState.Idle;
        private volatile bool _told; // the running agent knows the conversation; only for agents without a history of their own

        public ChatSession(IAgentConnection agent, IChatSink sink, Action<string, object> log = null, TimeSpan? startTimeout = null)
        {
            _agent = agent ?? throw new ArgumentNullException(nameof(agent));
            _sink = sink ?? throw new ArgumentNullException(nameof(sink));
            _log = log;
            _startTimeout = startTimeout ?? TimeSpan.FromSeconds(60);
        }

        public ChatState State
        {
            get
            {
                lock (_gate)
                    return _state;
            }
        }

        /// <summary>
        /// Gives the text of the conversation before the message being sent (<see cref="ChatRecorder.EarlierConversation()"/>), null when there is none. An agent that
        /// has just started without a memory gets it once, together with that message: a chat opened from the history or a program that was started anew.
        /// </summary>
        public Func<string> Earlier { get; set; }

        public string AgentName => _agent.DisplayName;

        /// <summary>Sends a message to the agent and waits for the end of the turn. Errors are shown in the chat window and are not thrown outward.</summary>
        public Task SendAsync(string text) => SendPromptAsync(new ChatPrompt(text));

        public async Task SendPromptAsync(ChatPrompt prompt)
        {
            if (string.IsNullOrWhiteSpace(prompt.Text))
                return;
            try
            {
                await _turn.WaitAsync(_lifetime.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            try
            {
                if (_disposed == 1)
                    return;
                if (!await EnsureStartedAsync().ConfigureAwait(false))
                    return;

                var earlier = KnowsConversation() ? null : Earlier?.Invoke();
                if (!string.IsNullOrEmpty(earlier))
                    prompt = prompt.After(earlier);
                _told = true;

                SetState(ChatState.Busy, null);
                using (var turn = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token))
                {
                    lock (_gate)
                        _turnCancellation = turn;
                    try
                    {
                        if (prompt.Images.Count != 0 && !(_agent is IAttachmentAgent))
                            _sink.Notice(Loc.T("Images unavailable. Only text will be sent."));
                        var stop = _agent is IAttachmentAgent rich
                            ? await rich.SendPromptAsync(prompt, turn.Token).ConfigureAwait(false)
                            : await _agent.PromptAsync(prompt.TextOnly, turn.Token).ConfigureAwait(false);
                        _sink.TurnFinished(stop);
                        SetState(ChatState.Ready, null);
                    }
                    catch (OperationCanceledException)
                    {
                        _sink.TurnFinished("cancelled");
                        SetState(ChatState.Ready, null);
                    }
                    catch (AgentException ex)
                    {
                        _log?.Invoke("agent-error", new { ex.Message, ex.Fatal });
                        _sink.Error(ex.Message);
                        if (ex.Fatal)
                        {
                            StopAgent();
                            SetState(ChatState.Failed, ex.Message);
                        }
                        else
                        {
                            SetState(ChatState.Ready, null);
                        }
                    }
                    finally
                    {
                        lock (_gate)
                            _turnCancellation = null;
                    }
                }
            }
            finally
            {
                _turn.Release();
            }
        }

        private bool KnowsConversation() =>
            _agent is IRestorableAgent restorable ? restorable.ExportHistory().Count > 0 : _told;

        /// <summary>
        /// Starts the agent without a message: an external engine tells its models and limits only when it runs. The chat does not become busy and shows no error.
        /// Returns the text of the problem; null: the agent is ready.
        /// </summary>
        public Task<string> PrepareAsync() => BetweenTurnsAsync(async () =>
        {
            var problem = await StartAgentAsync(quiet: true).ConfigureAwait(false);
            if (string.IsNullOrEmpty(problem))
                return null;
            StopAgent();
            _log?.Invoke("agent-failed", problem);
            return problem;
        }, null);

        /// <summary>
        /// Switches the model and the effort of an external engine for the next messages, never in the middle of an answer.
        /// false: the engine takes them only when the conversation is started anew. Throws <see cref="AgentException"/> when the engine refuses.
        /// </summary>
        public Task<bool> ChooseEngineModelAsync(string modelId, string effortId) => BetweenTurnsAsync(async () =>
        {
            if (!(_agent is IEngineControls controls))
                return false;
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token))
            {
                timeout.CancelAfter(_startTimeout);
                try
                {
                    return await controls.ChooseAsync(modelId, effortId, timeout.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!_lifetime.IsCancellationRequested)
                {
                    return false; // no answer: a new start takes the choice for certain
                }
            }
        }, true);

        /// <param name="closed">The answer while the chat is being closed: there is nothing left to do then.</param>
        private async Task<T> BetweenTurnsAsync<T>(Func<Task<T>> action, T closed)
        {
            try
            {
                await _turn.WaitAsync(_lifetime.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return closed;
            }
            try
            {
                return _disposed == 1 ? closed : await action().ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
            {
                return closed;
            }
            finally
            {
                _turn.Release();
            }
        }

        /// <summary>
        /// Stops the current answer. The agent ends the turn itself; if it does not manage within 10 seconds, the wait is cancelled forcibly.
        /// A start that the message waits for (a sign-in in the browser too) is given up at once.
        /// </summary>
        public void CancelTurn()
        {
            CancellationTokenSource turn, start;
            lock (_gate)
            {
                turn = _turnCancellation;
                start = _startCancellation;
                if (start != null)
                    _startStopped = true;
            }
            if (start != null)
            {
                Task.Run(() => CancelSafely(start)); // ending the program can take seconds, and this is the UI thread
                return;
            }
            if (turn == null)
                return;
            try
            {
                _agent.Cancel();
            }
            catch (Exception ex)
            {
                _log?.Invoke("cancel-failed", ex.Message);
            }
            Task.Delay(TimeSpan.FromSeconds(10)).ContinueWith(_ => CancelSafely(turn));
        }

        private static void CancelSafely(CancellationTokenSource source)
        {
            try
            {
                source.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The turn or the start has already ended.
            }
        }

        private async Task<bool> EnsureStartedAsync()
        {
            if (_agent.IsStarted)
                return true;

            SetState(ChatState.Starting, _agent.DisplayName);
            var problem = await StartAgentAsync().ConfigureAwait(false);
            bool stopped;
            lock (_gate)
            {
                stopped = _startStopped;
                _startStopped = false;
            }
            if (stopped && problem != "")
            {
                StopAgent();
                _sink.TurnFinished("cancelled");
                SetState(ChatState.Idle, null);
                return false;
            }
            if (problem == null)
            {
                SetState(ChatState.Ready, null);
                return true;
            }
            if (problem.Length > 0)
                Fail(problem);
            return false;
        }

        /// <param name="quiet">The user has sent nothing yet, see <see cref="IEngineControls.PrepareAsync"/>.</param>
        /// <returns>null: the agent is ready; empty: the chat is being closed; else what went wrong, for the user.</returns>
        private async Task<string> StartAgentAsync(bool quiet = false)
        {
            if (_agent.IsStarted)
                return null;
            try
            {
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token))
                {
                    void OnWaiting(bool waiting) => timeout.CancelAfter(waiting ? Timeout.InfiniteTimeSpan : _startTimeout);
                    var waits = _agent as IWaitsForUser;
                    if (waits != null)
                        waits.WaitingForUser += OnWaiting;
                    if (!quiet)
                        SetStartCancellation(timeout);
                    try
                    {
                        timeout.CancelAfter(_startTimeout);
                        await (quiet && _agent is IEngineControls engine ? engine.PrepareAsync(timeout.Token) : _agent.StartAsync(timeout.Token)).ConfigureAwait(false);
                    }
                    finally
                    {
                        SetStartCancellation(null);
                        if (waits != null)
                            waits.WaitingForUser -= OnWaiting;
                    }
                }
                _told = false;
                return null;
            }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
            {
                return "";
            }
            catch (OperationCanceledException)
            {
                return Loc.F("“{0}” did not answer within {1} s. Check the provider settings and keys.", _agent.DisplayName, (int)_startTimeout.TotalSeconds);
            }
            catch (AgentException ex)
            {
                return ex.Message;
            }
        }

        private void SetStartCancellation(CancellationTokenSource start)
        {
            lock (_gate)
                _startCancellation = start;
        }

        /// <summary>Stops an agent that failed. A restorable agent forgets its history then, and the empty one would be saved over the chat.</summary>
        private void StopAgent()
        {
            var restorable = _agent as IRestorableAgent;
            var history = restorable?.ExportHistory();
            _agent.Stop();
            restorable?.RestoreHistory(history);
        }

        private void Fail(string message)
        {
            StopAgent();
            _log?.Invoke("agent-failed", message);
            _sink.Error(message);
            SetState(ChatState.Failed, message);
        }

        private void SetState(ChatState state, string detail)
        {
            lock (_gate)
            {
                if (_state == ChatState.Stopped)
                    return;
                _state = state;
            }
            _sink.StateChanged(state, detail);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 1)
                return;
            lock (_gate)
                _state = ChatState.Stopped;
            _lifetime.Cancel();
            _agent.Dispose();
            _sink.StateChanged(ChatState.Stopped, null);
        }
    }
}
