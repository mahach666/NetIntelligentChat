using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Localization;
using NetIntelligentChat.Core.Settings;

namespace NetIntelligentChat.Core.Tools
{
    /// <summary>
    /// The live rules of the agent's file access for the whole chat: the folders from the settings, “read any folder”, the folders the user allowed
    /// on a card for this chat only, and the card itself. Every tool call takes a fresh <see cref="FolderPolicy"/> from <see cref="CurrentPolicy"/>,
    /// so a changed setting or a permission given a moment ago applies at once, without restarting the chat.
    /// </summary>
    public sealed class FileAccessBroker : IFolderRequester
    {
        private static readonly TimeSpan ConfirmTimeout = TimeSpan.FromMinutes(2);

        private readonly Func<FileAccessSettings> _settings;
        private readonly IReadOnlyList<string> _denied;
        private readonly IConfirmationService _confirmations;
        private readonly IAccessMemory _memory;
        private readonly Action<string, object> _log;
        private readonly List<FolderGrant> _chat = new List<FolderGrant>();
        private readonly object _gate = new object();

        /// <param name="settings">The current file settings (read on every call).</param>
        /// <param name="deniedFolders">Folders the agent never gets: the chat's own settings and history.</param>
        /// <param name="memory">Where “Always allow” is saved; without it the answer is the same as “for this chat”.</param>
        public FileAccessBroker(Func<FileAccessSettings> settings, IEnumerable<string> deniedFolders, IConfirmationService confirmations, IAccessMemory memory = null, Action<string, object> log = null)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
            _denied = (deniedFolders ?? Enumerable.Empty<string>()).Where(d => !string.IsNullOrWhiteSpace(d)).ToList();
            _confirmations = confirmations ?? throw new ArgumentNullException(nameof(confirmations));
            _memory = memory;
            _log = log;
        }

        /// <summary>Computer files are switched on in the settings (the folder list may still be empty).</summary>
        public bool Enabled => _settings()?.Enabled == true;

        /// <summary>The rules for one tool call; null if file access is switched off in the settings.</summary>
        public FolderPolicy CurrentPolicy()
        {
            var settings = _settings();
            if (settings == null || !settings.Enabled)
                return null;
            List<FolderGrant> grants;
            lock (_gate)
                grants = (settings.Folders ?? new List<FolderGrant>()).Concat(_chat).ToList();
            return new FolderPolicy(grants, _denied, settings.ReadAnywhere, this);
        }

        /// <summary>Forgets the folders allowed “for this chat”: a new chat starts with the settings alone.</summary>
        public void ForgetChatGrants()
        {
            lock (_gate)
                _chat.Clear();
        }

        public async Task<FolderGrant> RequestAsync(string folder, bool write, CancellationToken cancellation)
        {
            var root = Path.GetPathRoot(folder);
            var lines = new List<string> { Loc.F("Folder: {0}", folder) };
            if (!string.IsNullOrEmpty(root) && string.Equals(root.TrimEnd('\\', '/'), folder.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                lines.Add(Loc.T("This is a whole drive: everything on it will be open to the agent."));
            lines.Add(write
                ? Loc.T("The agent will be able to create and change files in this folder and its subfolders. Every change is still confirmed with a card.")
                : Loc.T("The agent will be able to read all files in this folder and its subfolders. What it reads goes to the model of the selected provider."));

            var request = new ConfirmationRequest
            {
                Title = write ? Loc.T("Change files in a folder") : Loc.T("Read files from a folder"),
                Lines = lines.ToArray(),
                ConfirmLabel = Loc.T("Allow for this chat"),
                RememberLabel = Loc.T("Always allow"),
            };
            var decision = await _confirmations.RequestAsync(request, ConfirmTimeout, cancellation).ConfigureAwait(false);
            _log?.Invoke("confirmation", new { tool = "folder-access", folder, write, decision = decision.ToString() });
            if (decision != ConfirmationDecision.Approved && decision != ConfirmationDecision.ApprovedAlways)
            {
                throw new ToolFailure(decision == ConfirmationDecision.Rejected
                    ? "The user did not allow access to the folder " + folder + ". Do not ask again unless the user asks you to."
                    : "Access to the folder " + folder + " was not confirmed.", declined: true);
            }

            var grant = new FolderGrant { Path = FolderPolicy.Normalized(folder), Write = write };
            lock (_gate)
            {
                var same = _chat.FirstOrDefault(g => string.Equals(g.Path, grant.Path, StringComparison.OrdinalIgnoreCase));
                if (same == null)
                    _chat.Add(new FolderGrant { Path = grant.Path, Write = grant.Write });
                else if (grant.Write)
                    same.Write = true;
            }
            if (decision == ConfirmationDecision.ApprovedAlways && _memory != null)
            {
                try
                {
                    _memory.RememberFolder(new FolderGrant { Path = grant.Path, Write = grant.Write });
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    _log?.Invoke("access-remember-failed", new { folder, ex.Message });
                }
            }
            return grant;
        }
    }
}
