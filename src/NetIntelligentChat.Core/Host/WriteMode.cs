using System;
using System.Threading;
using System.Threading.Tasks;

namespace NetIntelligentChat.Core.Host
{
    public enum WriteMode
    {
        /// <summary>The agent only reads. Write tools are not shown to the model and answer with a refusal.</summary>
        ReadOnly,

        /// <summary>Writing is allowed, but the user confirms every change with a card in the chat window.</summary>
        ReadWrite,
    }

    /// <summary>
    /// The agent's write access level as the user sees it: the Mode list under the input box. The first two are <see cref="WriteMode"/>,
    /// the third is writing without cards, and only with the user's explicit permission in the settings.
    /// </summary>
    public enum AccessLevel
    {
        /// <summary>The agent only reads.</summary>
        ReadOnly,

        /// <summary>The agent proposes changes, each confirmed with a card.</summary>
        Ask,

        /// <summary>The agent changes data at once, without cards. Not saved between runs.</summary>
        Auto,
    }

    /// <summary>The write mode switch shared by the chat window and all tools of the application and its modules.</summary>
    public sealed class WriteModeSwitch
    {
        /// <summary>The answer of a write tool in Read only mode: the model receives it as an error and does not retry.</summary>
        public const string ReadOnlyRefusal =
            "Writing is off: the chat works in Read only mode. Do not try to change data. " +
            "If a change is needed, ask the user to turn writing on in the Mode list under the input box.";

        private readonly object _gate = new object();
        private int _mode;
        private int _auto;

        public WriteModeSwitch(WriteMode initial = WriteMode.ReadOnly)
        {
            _mode = (int)initial;
        }

        public WriteMode Mode => (WriteMode)Volatile.Read(ref _mode);

        /// <summary>Writing is allowed and confirmation cards are not shown (<see cref="AccessLevel.Auto"/>). Only together with <see cref="WriteMode.ReadWrite"/>.</summary>
        public bool AutoApprove => Mode == WriteMode.ReadWrite && Volatile.Read(ref _auto) == 1;

        public AccessLevel Level => Mode == WriteMode.ReadOnly ? AccessLevel.ReadOnly : AutoApprove ? AccessLevel.Auto : AccessLevel.Ask;

        public event EventHandler Changed;

        /// <summary>Selects Read only or Ask first; this call turns off writing without cards.</summary>
        public void Set(WriteMode mode) => Set(mode == WriteMode.ReadOnly ? AccessLevel.ReadOnly : AccessLevel.Ask);

        public void Set(AccessLevel level)
        {
            bool changed;
            lock (_gate)
            {
                var mode = level == AccessLevel.ReadOnly ? WriteMode.ReadOnly : WriteMode.ReadWrite;
                var auto = level == AccessLevel.Auto ? 1 : 0;
                changed = _mode != (int)mode || _auto != auto;
                Volatile.Write(ref _mode, (int)mode);
                Volatile.Write(ref _auto, auto);
            }
            if (changed)
                Changed?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// Write confirmation. In the mode without cards it allows at once (and logs it) unless the request has <see cref="ConfirmationRequest.AlwaysAsk"/>, otherwise it asks the user.
        /// Only for writing data: the web and extension calls are confirmed according to their own settings and are not cancelled by this mode.
        /// </summary>
        public Task<ConfirmationDecision> ConfirmWriteAsync(IConfirmationService service, ConfirmationRequest request, TimeSpan timeout,
            CancellationToken cancellation, Action<string, object> log = null, string tool = null)
        {
            if (AutoApprove && request?.AlwaysAsk != true)
            {
                log?.Invoke("write-auto-approved", new { tool, request?.Title });
                return Task.FromResult(ConfirmationDecision.Approved);
            }
            return service.RequestAsync(request, timeout, cancellation);
        }
    }
}
