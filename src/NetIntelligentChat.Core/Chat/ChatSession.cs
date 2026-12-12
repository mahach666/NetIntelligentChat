using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NetIntelligentChat.Core.Localization;

namespace NetIntelligentChat.Core.Chat
{
    public enum ChatState
    {
        /// <summary>Агент не запущен. Запустится при первом сообщении.</summary>
        Idle,
        Starting,
        Ready,
        /// <summary>Агент отвечает.</summary>
        Busy,
        /// <summary>Агент не запустился или соединение потеряно. Следующее сообщение попробует снова.</summary>
        Failed,
        Stopped,
    }

    /// <summary>Что чат показывает пользователю. Методы вызываются из фоновых потоков, интерфейс сам переходит в свой поток.</summary>
    public interface IChatSink
    {
        void StateChanged(ChatState state, string detail);
        void AssistantText(string chunk);
        void AssistantThought(string chunk);

        /// <summary>Вызов инструмента агентом: начало и обновления статуса (pending, in_progress, completed, failed) с одним id.</summary>
        void ToolActivity(string id, string title, string status);

        void TurnFinished(string stopReason);
        void Error(string message);
        void Notice(string message);

        /// <summary>Внешний движок просит разрешение. Вернуть optionId выбранного варианта или null (отмена).</summary>
        Task<string> AskPermissionAsync(AcpPermissionRequest request, CancellationToken cancellation);
    }

    /// <summary>
    /// Одна беседа с агентом: следит за состоянием, пускает сообщения по одному, сообщает об ошибках.
    /// Сам агент (встроенный или внешний движок) скрыт за <see cref="IAgentConnection"/>.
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
        private int _disposed;
        private ChatState _state = ChatState.Idle;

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

        public string AgentName => _agent.DisplayName;

        /// <summary>Отправляет сообщение агенту и ждёт конца хода. Ошибки показываются в окне чата и наружу не бросаются.</summary>
        public async Task SendAsync(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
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

                SetState(ChatState.Busy, null);
                using (var turn = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token))
                {
                    lock (_gate)
                        _turnCancellation = turn;
                    try
                    {
                        var stop = await _agent.PromptAsync(text, turn.Token).ConfigureAwait(false);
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
                            _agent.Stop();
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

        /// <summary>Останавливает текущий ответ. Агент завершит ход сам; если не успеет за 10 секунд, ожидание отменяется принудительно.</summary>
        public void CancelTurn()
        {
            CancellationTokenSource turn;
            lock (_gate)
                turn = _turnCancellation;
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
            Task.Delay(TimeSpan.FromSeconds(10)).ContinueWith(_ =>
            {
                try
                {
                    turn.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // Ход уже закончился.
                }
            });
        }

        private async Task<bool> EnsureStartedAsync()
        {
            if (_agent.IsStarted)
                return true;

            SetState(ChatState.Starting, _agent.DisplayName);
            try
            {
                using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token))
                {
                    timeout.CancelAfter(_startTimeout);
                    await _agent.StartAsync(timeout.Token).ConfigureAwait(false);
                }
                SetState(ChatState.Ready, null);
                return true;
            }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
            {
                return false;
            }
            catch (OperationCanceledException)
            {
                Fail(Loc.F("“{0}” did not answer within {1} s. Check the provider settings and keys.", _agent.DisplayName, (int)_startTimeout.TotalSeconds));
                return false;
            }
            catch (AgentException ex)
            {
                Fail(ex.Message);
                return false;
            }
        }

        private void Fail(string message)
        {
            _agent.Stop();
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
