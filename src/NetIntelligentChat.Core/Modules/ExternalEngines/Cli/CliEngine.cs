using System.Collections.Generic;
using NetIntelligentChat.Core.Rpc;

namespace NetIntelligentChat.Core.Acp
{
    /// <summary>
    /// A coding-agent CLI the chat can drive over the Agent Client Protocol (ACP, JSON-RPC on stdio).
    /// The chat never touches the CLI's credentials: signing in is done by the CLI itself, with the user's own account or key.
    /// All text fields are English and are translated at display time (<c>Loc.T(field)</c>).
    /// </summary>
    public sealed class CliEngine
    {
        /// <summary>Stable identifier stored in settings (<c>ChatSettings.EngineId</c>), lower case, e.g. <c>gemini</c>.</summary>
        public string Id { get; set; }

        /// <summary>Name shown in the engine list.</summary>
        public string Name { get; set; }

        /// <summary>What the program speaks. Entries of the user's <c>engines.json</c> are ACP programs.</summary>
        public EngineProtocol Protocol { get; set; }

        /// <summary>Executable names to look for in PATH and well-known folders, most specific first (Windows shims first).</summary>
        public string[] Executables { get; set; } = new string[0];

        /// <summary>
        /// For an entry that is an adapter: the names of the program it works with (<c>codex</c> for <c>codex-acp</c>). Found without the adapter, it means that
        /// the user has the program and only the adapter is missing. Empty: the entry is the program itself.
        /// </summary>
        public string[] BaseExecutables { get; set; } = new string[0];

        /// <summary>Arguments that switch the program into ACP mode (for example <c>--acp</c>); empty when the program speaks ACP by default.</summary>
        public string[] Arguments { get; set; } = new string[0];

        /// <summary>
        /// npm package that provides the same program when it is not installed (run as <c>npx -y package</c>). Used only when the user
        /// allowed package runners in the settings, because it downloads and runs code from the npm registry.
        /// </summary>
        public string NpxPackage { get; set; }

        /// <summary>
        /// Secure hosts (name only) the program talks to when it works: its service, not the npm registry. The certificate test of the settings opens test
        /// connections to them, because an antivirus can replace the certificates of one host and leave another alone. Empty: the npm registry is tested.
        /// </summary>
        public string[] Hosts { get; set; } = new string[0];

        /// <summary>Environment variables the engine always gets (for example to switch off auto-update). Values from the user's settings win.</summary>
        public IDictionary<string, string> Environment { get; set; } = new Dictionary<string, string>();

        /// <summary>How to install the program (English text).</summary>
        public string InstallHint { get; set; }

        /// <summary>How to sign in to the engine's service (English text). The engine does it itself; the chat only shows the instruction.</summary>
        public string SignInHint { get; set; }

        /// <summary>
        /// Arguments with which the same program signs the user in in a console, for programs whose ACP mode cannot do it (for example <c>login</c> for
        /// <c>cursor-agent login</c>). Used by the Sign in button when the program offers no sign-in over ACP. Empty: there is no such command.
        /// </summary>
        public string[] LoginArguments { get; set; } = new string[0];

        /// <summary>
        /// true: the program has no login command; its own screen signs the user in (Qwen Code: <c>/auth</c>). The Sign in button then starts the program
        /// without arguments in a console window, after <see cref="LoginNote"/> has told the user what to do there.
        /// </summary>
        public bool LoginInteractive { get; set; }

        /// <summary>What to do in the console window of a sign-in (English text, translated when shown). Shown in the confirmation before the window opens.</summary>
        public string LoginNote { get; set; }

        /// <summary>
        /// Identifiers of the ACP sign-in methods the chat may run (the program may list more). Null: all of them. Used to keep to a provider's terms,
        /// for example only the console sign-in that bills an API account.
        /// </summary>
        public string[] AuthMethods { get; set; }

        /// <summary>The provider's terms that matter for this connection (English text). Shown next to the engine so the user can decide.</summary>
        public string Terms { get; set; }

        /// <summary>Names of environment variables with which the engine uses an API key instead of an account (for the hint in the settings).</summary>
        public string[] ApiKeyVariables { get; set; } = new string[0];

        /// <summary>Project or documentation page.</summary>
        public string HomePage { get; set; }

        /// <summary>true: defined by the user's <c>engines.json</c> instead of the built-in list.</summary>
        public bool FromUser { get; set; }
    }
}
