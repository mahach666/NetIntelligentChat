using System.IO;

namespace NetIntelligentChat.Core.Settings
{
    /// <summary>The chat's directories in the user's profile. Everything the chat writes to disk is here; it does not change the application's data or its directory.</summary>
    public sealed class ChatPaths
    {
        public ChatPaths(string root)
        {
            Root = root;
        }

        /// <summary>The host's data folder: %LocalAppData%\&lt;productId&gt; (see <see cref="Host.ChatProfile.ProductId"/>).</summary>
        public static ChatPaths ForLocalAppData(string localAppData, string productId = "NetIntelligentChat") => new ChatPaths(Path.Combine(localAppData, productId));

        public string Root { get; }
        public string SettingsFile => Path.Combine(Root, "settings.json");
        public string Logs => Path.Combine(Root, "logs");

        /// <summary>An empty working folder for the agent: it must not see the user's files.</summary>
        public string Workspace => Path.Combine(Root, "workspace");

        /// <summary>Chat history (encrypted files).</summary>
        public string Chats => Path.Combine(Root, "chats");

        /// <summary>.md and .txt files with rules for the agent: added to the system prompt.</summary>
        public string Instructions => Path.Combine(Root, "instructions");

        /// <summary>Chat commands: the file commands\name.md becomes the command "/name".</summary>
        public string Commands => Path.Combine(Root, "commands");

        /// <summary>Folders closed to the agent's file tools even if the user allowed the parent folder: the settings and the history are here.</summary>
        public string[] Protected => new[] { Root };

        public string EngineRoot(string engineId) => Path.Combine(Root, "engines", engineId);

        public void EnsureCreated()
        {
            Directory.CreateDirectory(Root);
            Directory.CreateDirectory(Logs);
            Directory.CreateDirectory(Workspace);
            Directory.CreateDirectory(Instructions);
            Directory.CreateDirectory(Commands);
        }
    }
}
