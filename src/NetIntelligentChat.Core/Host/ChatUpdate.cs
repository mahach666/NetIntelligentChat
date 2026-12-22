using System;
using System.Threading;
using System.Threading.Tasks;

namespace NetIntelligentChat.Core.Host
{
    /// <summary>A host-supplied check result. Only the host knows how to obtain and apply this exact package.</summary>
    public sealed class ChatUpdate
    {
        public string Message { get; }
        public string Confirmation { get; }
        public Func<CancellationToken, Task<string>> InstallAsync { get; }

        public ChatUpdate(string message, string confirmation = null, Func<CancellationToken, Task<string>> installAsync = null)
        {
            if (string.IsNullOrWhiteSpace(message)) throw new ArgumentException(nameof(message));
            if (installAsync != null && string.IsNullOrWhiteSpace(confirmation)) throw new ArgumentException(nameof(confirmation));
            Message = message;
            Confirmation = confirmation;
            InstallAsync = installAsync;
        }
    }

    /// <summary>Serializes checks and invalidates previous offers before any new check or installation.</summary>
    public sealed class ChatUpdateSession : IDisposable
    {
        private readonly Func<bool, CancellationToken, Task<ChatUpdate>> _check;
        private readonly CancellationTokenSource _lifetime = new CancellationTokenSource();
        private int _busy;
        public event Action Changed;
        public ChatUpdate Current { get; private set; }
        public bool Busy => Volatile.Read(ref _busy) != 0;

        public ChatUpdateSession(Func<bool, CancellationToken, Task<ChatUpdate>> check) =>
            _check = check ?? throw new ArgumentNullException(nameof(check));

        public async Task CheckAsync(bool manual)
        {
            if (Interlocked.Exchange(ref _busy, 1) != 0) return;
            try
            {
                Current = null;
                _lifetime.Token.ThrowIfCancellationRequested();
                var result = await _check(manual, _lifetime.Token);
                _lifetime.Token.ThrowIfCancellationRequested();
                Current = result ?? throw new InvalidOperationException("Missing update status.");
            }
            finally { Volatile.Write(ref _busy, 0); Changed?.Invoke(); }
        }

        public async Task InstallAsync(ChatUpdate confirmed)
        {
            if (Interlocked.Exchange(ref _busy, 1) != 0) throw new InvalidOperationException("Update in progress.");
            try
            {
                _lifetime.Token.ThrowIfCancellationRequested();
                if (confirmed?.InstallAsync == null || !ReferenceEquals(confirmed, Current))
                    throw new InvalidOperationException("Check for updates again.");
                Current = null;
                var result = await confirmed.InstallAsync(_lifetime.Token);
                Current = new ChatUpdate(result);
            }
            finally { Volatile.Write(ref _busy, 0); Changed?.Invoke(); }
        }

        public void Dispose() => _lifetime.Cancel();
    }
}
