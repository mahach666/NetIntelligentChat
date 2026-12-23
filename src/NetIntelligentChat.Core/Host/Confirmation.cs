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

        /// <summary>
        /// Only for a request that has <see cref="ConfirmationRequest.RememberLabel"/>: the user allowed it and asked to remember the permission
        /// (for example “always allow this folder”). A request without that label never gets this answer.
        /// </summary>
        ApprovedAlways,
    }

    public sealed class ConfirmationRequest
    {
        public string Title { get; set; }
        public string[] Lines { get; set; }

        /// <summary>The text of the “yes” button. Empty: “Confirm”.</summary>
        public string ConfirmLabel { get; set; }

        /// <summary>
        /// A second “yes” button between “yes” and “Decline”, for a permission the user may want to keep (“Always allow”). The answer to it is
        /// <see cref="ConfirmationDecision.ApprovedAlways"/>. Empty: the card has no such button.
        /// </summary>
        public string RememberLabel { get; set; }

        /// <summary>
        /// Show the card also in the “No confirmations” mode: for a change that is hard to undo or reaches beyond the open document (deleting many
        /// objects, synchronizing, sending). Use it sparingly, the user chose that mode on purpose.
        /// </summary>
        public bool AlwaysAsk { get; set; }
    }

    /// <summary>A confirmation card in the chat window. It does not depend on what the agent engine shows.</summary>
    public interface IConfirmationService
    {
        Task<ConfirmationDecision> RequestAsync(ConfirmationRequest request, TimeSpan timeout, CancellationToken cancellation);
    }
}
