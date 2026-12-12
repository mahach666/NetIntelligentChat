using System;
using System.Threading;
using System.Threading.Tasks;

namespace NetIntelligentChat.Core.Host
{
    public enum ConfirmationDecision
    {
        Approved,
        Rejected,
        TimedOut,
        Cancelled,
    }

    public sealed class ConfirmationRequest
    {
        public string Title { get; set; }
        public string[] Lines { get; set; }
    }

    /// <summary>A confirmation card in the chat window. It does not depend on what the agent engine shows.</summary>
    public interface IConfirmationService
    {
        Task<ConfirmationDecision> RequestAsync(ConfirmationRequest request, TimeSpan timeout, CancellationToken cancellation);
    }
}
