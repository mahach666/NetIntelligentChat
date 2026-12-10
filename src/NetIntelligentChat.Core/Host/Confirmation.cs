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

    /// <summary>Карточка подтверждения в окне чата. Не зависит от того, что показывает движок агента.</summary>
    public interface IConfirmationService
    {
        Task<ConfirmationDecision> RequestAsync(ConfirmationRequest request, TimeSpan timeout, CancellationToken cancellation);
    }
}
