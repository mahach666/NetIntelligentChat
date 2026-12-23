using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NetIntelligentChat.Core.Extensibility;
using NetIntelligentChat.Core.Tools;

namespace NetIntelligentChat.Core.Modules
{
    /// <summary>
    /// The application's side of <see cref="HostCalls"/>: runs a piece of a module's tool where the application's API may be used (its own thread, a valid
    /// API context) and surrounds it with what the application needs, for example one undo entry. The host passes it to <c>ChatHostBuilder.ModuleCalls</c>.
    /// </summary>
    public interface IHostCallExecutor
    {
        /// <summary>
        /// Runs <paramref name="action"/> and returns its result; an exception of the action goes on unchanged. The argument of the action is up to the application
        /// (its documentation tells the authors of modules what it is). While the action waits for its turn, <paramref name="cancellation"/> cancels it.
        /// The action may itself ask for another run from the same thread.
        /// </summary>
        /// <param name="options">What the module asked for beyond the default, in the application's own format; null: nothing. Refuse what you do not know with a <see cref="ToolFailure"/>.</param>
        Task<object> RunAsync(HostCall call, Func<object, object> action, string options, CancellationToken cancellation);
    }

    /// <summary>The call of a module's tool that a piece of work belongs to.</summary>
    public sealed class HostCall
    {
        private readonly List<string> _notes = new List<string>();

        internal HostCall(string sourceId, string sourceTitle, string tool, bool write, bool confirming)
        {
            SourceId = sourceId;
            SourceTitle = sourceTitle;
            Tool = tool;
            Write = write;
            Confirming = confirming;
        }

        public string SourceId { get; }
        public string SourceTitle { get; }

        /// <summary>The tool name without the source prefix.</summary>
        public string Tool { get; }

        /// <summary>It is a write tool.</summary>
        public bool Write { get; }

        /// <summary>The confirmation card is being prepared: the user has not agreed yet, nothing may be changed.</summary>
        public bool Confirming { get; }

        /// <summary>Whether the work may change the application's data: a write tool after the confirmation.</summary>
        public bool MayChange => Write && !Confirming;

        /// <summary>Tells the model something the module does not know or did not say, for example that the application rejected a part of the change.</summary>
        public void AddNote(string note)
        {
            if (string.IsNullOrWhiteSpace(note))
                return;
            lock (_notes)
            {
                if (!_notes.Contains(note))
                    _notes.Add(note);
            }
        }

        internal IReadOnlyList<string> Notes
        {
            get
            {
                lock (_notes)
                    return _notes.ToList();
            }
        }
    }

    /// <summary>
    /// The host calls of one tool call. It hands out the token, and when the tool call is over nothing that still waits in the application's queue can start:
    /// the answer to the model stays true.
    /// </summary>
    internal sealed class HostCallScope : IDisposable
    {
        [ThreadStatic]
        private static HostCallScope _inside;

        private readonly IHostCallExecutor _executor;
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();
        private readonly TaskCompletionSource<bool> _idle = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly object _gate = new object();
        private bool _closed;
        private int _running;

        /// <param name="executor">null: the application offers no host calls.</param>
        public HostCallScope(IHostCallExecutor executor, HostCall call)
        {
            _executor = executor;
            Call = call;
            if (executor != null)
                Token = HostCalls.Offer(RunAsync);
        }

        public HostCall Call { get; }

        /// <summary>null if the application offers no host calls.</summary>
        public string Token { get; }

        /// <summary>The module asked for the application's context.</summary>
        public bool Requested { get; private set; }

        /// <summary>At least one piece of work got its turn.</summary>
        public bool Started { get; private set; }

        /// <summary>The time of the tool call ran out.</summary>
        public bool Expired { get; set; }

        private async Task<object> RunAsync(Func<object, object> action, string options, CancellationToken cancellation)
        {
            var nested = _inside == this;
            lock (_gate)
            {
                if (_closed && !nested)
                    throw new ToolFailure("The tool call this work belongs to has ended.");
                Requested = true;
            }
            // Work that asks for more work from inside is running already and is not interrupted.
            using (var stop = nested ? CancellationTokenSource.CreateLinkedTokenSource(cancellation) : CancellationTokenSource.CreateLinkedTokenSource(cancellation, _stop.Token))
                return await _executor.RunAsync(Call, state => Enter(action, state, nested), options, stop.Token).ConfigureAwait(false);
        }

        private object Enter(Func<object, object> action, object state, bool nested)
        {
            lock (_gate)
            {
                if (_closed && !nested)
                    throw new OperationCanceledException();
                Started = true;
                _running++;
            }
            var outer = _inside;
            _inside = this;
            try
            {
                return action(state);
            }
            finally
            {
                _inside = outer;
                lock (_gate)
                {
                    if (--_running == 0 && _closed)
                        _idle.TrySetResult(true);
                }
            }
        }

        /// <summary>From now on nothing new starts. The task ends when the work that is already running has finished.</summary>
        public Task CloseAsync()
        {
            lock (_gate)
            {
                _closed = true;
                if (_running == 0)
                    _idle.TrySetResult(true);
            }
            _stop.Cancel();
            return _idle.Task;
        }

        public void Dispose()
        {
            if (Token != null)
                HostCalls.Withdraw(Token);
            CloseAsync();
        }
    }
}
