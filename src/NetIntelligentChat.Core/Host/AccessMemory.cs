using NetIntelligentChat.Core.Settings;

namespace NetIntelligentChat.Core.Host
{
    /// <summary>
    /// Where a permission the user gave on a card with “Always allow” is kept: the host adds it to the saved settings (the folder list or the list of
    /// hosts) without interrupting the conversation, so it also shows in the settings window the next time it opens.
    /// </summary>
    public interface IAccessMemory
    {
        /// <summary>Adds the folder to the allowed list (or gives an existing entry the write right).</summary>
        void RememberFolder(FolderGrant grant);

        /// <summary>Adds the host name to the list of hosts the agent visits without asking.</summary>
        void RememberWebHost(string host);
    }
}
