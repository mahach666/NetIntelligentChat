using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Localization;
using NetIntelligentChat.Core.Rpc;
using NetIntelligentChat.Core.Settings;

namespace NetIntelligentChat.Core.Acp
{
    /// <summary>
    /// The list of agent CLIs that can be selected as the chat's engine. The built-in entries carry the ACP launch line published in the
    /// ACP registry (https://agentclientprotocol.com/get-started/registry) and the npm metadata of each package, snapshot of 2026-12-12.
    /// Users add or replace entries in <c>engines.json</c> in the chat's data folder, so a new CLI does not need a new release.
    /// </summary>
    public static class CliCatalog
    {
        /// <summary>Identifiers that belong to profiles of their own and cannot be redefined in <c>engines.json</c>.</summary>
        private static readonly HashSet<string> Reserved = new HashSet<string>(StringComparer.Ordinal)
        {
            EngineIds.BuiltIn, EngineIds.OpenCode, EngineIds.Goose, EngineIds.Custom,
        };

        private static readonly Regex IdPattern = new Regex("^[a-z0-9][a-z0-9_-]{0,31}$", RegexOptions.Compiled);

        /// <summary>File name of the user's catalog extension in <see cref="ChatPaths.Root"/>.</summary>
        public const string UserFileName = "engines.json";

        /// <summary>Built-in entries, Windows launch lines first. Order is the order in the engine list.</summary>
        public static IReadOnlyList<CliEngine> BuiltIn { get; } = new[]
        {
            new CliEngine
            {
                // The program itself, with the account the user signed in to in it. The next entry is an adapter built on the Agent SDK, for which Anthropic allows only API keys.
                Id = "claude-code",
                Name = "Claude",
                Protocol = EngineProtocol.ClaudeStream,
                Executables = new[] { "claude.exe", "claude.cmd", "claude" },
                NpxPackage = "@anthropic-ai/claude-code",
                Hosts = new[] { "api.anthropic.com" },
                InstallHint = Loc.K("Install it from claude.com/claude-code, or install Node.js and run: npm install -g @anthropic-ai/claude-code"),
                SignInHint = Loc.K("Press Sign in: the claude program opens its own login page in your browser. If you already use claude in a terminal, you are signed in. The chat never sees the sign-in."),
                Terms = Loc.K("The chat starts the claude program installed on this computer. It answers with your own account and counts against its limits, and Anthropic's terms apply to it. The terms do not say directly whether another application may start the program with a subscription; if that matters to you, use an API key."),
                ApiKeyVariables = new[] { "ANTHROPIC_API_KEY" },
                LoginArguments = new[] { "auth", "login" },
                HomePage = "https://code.claude.com/docs",
            },
            new CliEngine
            {
                Id = "claude",
                Name = "Claude (Agent SDK adapter)",
                Executables = new[] { "claude-agent-acp.cmd", "claude-agent-acp.exe", "claude-agent-acp" },
                NpxPackage = "@agentclientprotocol/claude-agent-acp",
                Hosts = new[] { "api.anthropic.com" },
                InstallHint = Loc.K("Install Node.js 22 or newer, then run: npm install -g @agentclientprotocol/claude-agent-acp"),
                SignInHint = Loc.K("Add ANTHROPIC_API_KEY (or your Amazon Bedrock / Google Vertex credentials) to the environment variables below."),
                Terms = Loc.K("Anthropic does not allow products built on its Agent SDK to sign in with a Claude.ai subscription or to route requests through it. Use an API key or a cloud provider credential here."),
                ApiKeyVariables = new[] { "ANTHROPIC_API_KEY" },
                LoginArguments = new[] { "--cli", "auth", "login", "--console" },
                AuthMethods = new[] { "console-login" }, // not "claude-login": that one signs in with a claude.ai subscription, which Anthropic does not allow here
                HomePage = "https://github.com/agentclientprotocol/claude-agent-acp",
            },
            new CliEngine
            {
                Id = "codex",
                Name = "Codex (OpenAI)",
                Executables = new[] { "codex-acp.cmd", "codex-acp.exe", "codex-acp" },
                BaseExecutables = new[] { "codex.exe", "codex.cmd", "codex" },
                NpxPackage = "@agentclientprotocol/codex-acp",
                Hosts = new[] { "api.openai.com", "chatgpt.com" },
                InstallHint = Loc.K("Install Node.js, then run: npm install -g @agentclientprotocol/codex-acp"),
                SignInHint = Loc.K("Press Sign in: the Codex program opens its own ChatGPT login page in your browser. Or add OPENAI_API_KEY to the environment variables below. The chat never sees the sign-in."),
                Terms = Loc.K("The sign-in belongs to the Codex program on this computer and is used only by it."),
                ApiKeyVariables = new[] { "OPENAI_API_KEY", "CODEX_API_KEY" },
                HomePage = "https://github.com/agentclientprotocol/codex-acp",
            },
            new CliEngine
            {
                Id = "gemini",
                Name = "Gemini CLI",
                Executables = new[] { "gemini.cmd", "gemini.exe", "gemini" },
                Arguments = new[] { "--acp" },
                NpxPackage = "@google/gemini-cli",
                Hosts = new[] { "generativelanguage.googleapis.com", "cloudcode-pa.googleapis.com" },
                InstallHint = Loc.K("Install Node.js 20 or newer, then run: npm install -g @google/gemini-cli"),
                SignInHint = Loc.K("Start gemini once in a terminal and choose how to sign in (Google account or API key), or add GEMINI_API_KEY to the environment variables below."),
                ApiKeyVariables = new[] { "GEMINI_API_KEY" },
                HomePage = "https://github.com/google-gemini/gemini-cli",
            },
            new CliEngine
            {
                Id = "copilot",
                Name = "GitHub Copilot CLI",
                Executables = new[] { "copilot.cmd", "copilot.exe", "copilot" },
                Arguments = new[] { "--acp" },
                NpxPackage = "@github/copilot",
                Hosts = new[] { "api.github.com", "api.githubcopilot.com" },
                InstallHint = Loc.K("Install with: npm install -g @github/copilot (or: winget install GitHub.Copilot)."),
                SignInHint = Loc.K("Start copilot once in a terminal and run /login. A GitHub Copilot subscription is required; the sign-in stays inside the Copilot CLI."),
                Terms = Loc.K("This uses your own Copilot subscription through GitHub's official CLI, so the chat never handles a Copilot token."),
                HomePage = "https://github.com/github/copilot-cli",
            },
            new CliEngine
            {
                Id = "qwen",
                Name = "Qwen Code",
                Executables = new[] { "qwen.cmd", "qwen.exe", "qwen" },
                // Qwen Code's own default is "auto" (its model approves the actions it judges safe), so the chat's confirmation cards would be skipped; "default" asks for file edits and commands over ACP.
                Arguments = new[] { "--acp", "--approval-mode", "default" },
                NpxPackage = "@qwen-code/qwen-code",
                Hosts = new[] { "api.qwen.ai", "chat.qwen.ai" },
                InstallHint = Loc.K("Install Node.js 22 or newer, then run: npm install -g @qwen-code/qwen-code"),
                SignInHint = Loc.K("Press Sign in: Qwen Code opens in a console window. Choose the Qwen account sign-in in its menu (or type /auth) and finish it in the browser. Or add the provider's API key to the environment variables below."),
                // Qwen Code lists only the "OpenAI key" method over ACP; its browser sign-in (Qwen OAuth) is done on its own screen (/auth), and there is no login command.
                LoginInteractive = true,
                LoginNote = Loc.K("In the window that opens, choose the Qwen account sign-in in the menu (if there is no menu, type /auth) and finish it in the browser. Then close the window (Ctrl+C twice) and press Check the program."),
                ApiKeyVariables = new[] { "OPENAI_API_KEY", "OPENAI_BASE_URL", "OPENAI_MODEL" },
                HomePage = "https://github.com/QwenLM/qwen-code",
            },
            new CliEngine
            {
                Id = "kimi",
                Name = "Kimi Code",
                Executables = new[] { "kimi.cmd", "kimi.exe", "kimi" },
                Arguments = new[] { "acp" },
                NpxPackage = "@moonshot-ai/kimi-code",
                Hosts = new[] { "api.kimi.com", "api.moonshot.ai" },
                InstallHint = Loc.K("Install Node.js 22 or newer, then run: npm install -g @moonshot-ai/kimi-code"),
                SignInHint = Loc.K("Start kimi once in a terminal and sign in."),
                LoginArguments = new[] { "login" },
                HomePage = "https://github.com/MoonshotAI/kimi-cli",
            },
            new CliEngine
            {
                Id = "cursor",
                Name = "Cursor Agent",
                Executables = new[] { "cursor-agent.cmd", "cursor-agent.exe", "cursor-agent" },
                Arguments = new[] { "acp" },
                InstallHint = Loc.K("Install the Cursor CLI from cursor.com/cli."),
                SignInHint = Loc.K("Run cursor-agent login once in a terminal."),
                LoginArguments = new[] { "login" },
                HomePage = "https://cursor.com/cli",
            },
            new CliEngine
            {
                Id = "junie",
                Name = "Junie (JetBrains)",
                Executables = new[] { "junie.exe", "junie.cmd", "junie.bat", "junie" },
                Arguments = new[] { "--acp=true" },
                InstallHint = Loc.K("Install the Junie CLI from jetbrains.com/junie."),
                SignInHint = Loc.K("Sign in with your JetBrains account in the Junie CLI, or add JUNIE_API_KEY to the environment variables below."),
                ApiKeyVariables = new[] { "JUNIE_API_KEY" },
                HomePage = "https://www.jetbrains.com/junie/",
            },
            new CliEngine
            {
                Id = "cline",
                Name = "Cline",
                Executables = new[] { "cline.cmd", "cline.exe", "cline" },
                Arguments = new[] { "--acp" },
                NpxPackage = "cline",
                Hosts = new[] { "api.cline.bot" },
                InstallHint = Loc.K("Install Node.js, then run: npm install -g cline"),
                SignInHint = Loc.K("Run cline auth once in a terminal to choose the provider and key."),
                LoginArguments = new[] { "auth" },
                HomePage = "https://github.com/cline/cline",
            },
            new CliEngine
            {
                Id = "auggie",
                Name = "Augment (Auggie)",
                Executables = new[] { "auggie.cmd", "auggie.exe", "auggie" },
                Arguments = new[] { "--acp" },
                NpxPackage = "@augmentcode/auggie",
                Environment = new Dictionary<string, string> { ["AUGMENT_DISABLE_AUTO_UPDATE"] = "1" },
                InstallHint = Loc.K("Install Node.js 20 or newer, then run: npm install -g @augmentcode/auggie"),
                SignInHint = Loc.K("Run auggie login once in a terminal."),
                LoginArguments = new[] { "login" },
                HomePage = "https://docs.augmentcode.com/cli/overview",
            },
            new CliEngine
            {
                Id = "kilo",
                Name = "Kilo Code",
                Executables = new[] { "kilo.cmd", "kilo.exe", "kilo", "kilocode.cmd" },
                Arguments = new[] { "acp" },
                NpxPackage = "@kilocode/cli",
                Hosts = new[] { "api.kilo.ai" },
                InstallHint = Loc.K("Install Node.js, then run: npm install -g @kilocode/cli"),
                SignInHint = Loc.K("Start kilo once in a terminal to sign in or to add a provider key."),
                LoginArguments = new[] { "auth", "login" },
                AuthMethods = new string[0], // its ACP "kilo-login" method does nothing: the sign-in is the console command
                HomePage = "https://kilo.ai",
            },
            new CliEngine
            {
                Id = "vibe",
                Name = "Mistral Vibe",
                Executables = new[] { "vibe-acp.exe", "vibe-acp.cmd", "vibe-acp" },
                InstallHint = Loc.K("Install Mistral Vibe (it provides the vibe-acp program)."),
                SignInHint = Loc.K("Add MISTRAL_API_KEY to the environment variables below, or set it up once with the vibe command."),
                ApiKeyVariables = new[] { "MISTRAL_API_KEY" },
                HomePage = "https://github.com/mistralai/mistral-vibe",
            },
        };

        /// <summary>Built-in entries followed by the user's entries (an entry with an existing id replaces the built-in one).</summary>
        public static IReadOnlyList<CliEngine> Load(string userFile, out IReadOnlyList<string> problems)
        {
            var issues = new List<string>();
            problems = issues;
            var result = BuiltIn.ToList();
            if (string.IsNullOrEmpty(userFile) || !File.Exists(userFile))
                return result;

            JObject root;
            try
            {
                root = JObject.Parse(File.ReadAllText(userFile));
            }
            catch (Exception ex) when (ex is JsonException || ex is IOException || ex is UnauthorizedAccessException)
            {
                issues.Add(UserFileName + ": " + ex.Message);
                return result;
            }

            var entries = root["engines"] as JArray;
            if (entries == null)
            {
                issues.Add(UserFileName + ": missing \"engines\" array");
                return result;
            }

            var index = 0;
            foreach (var token in entries)
            {
                index++;
                var engine = ParseUserEntry(token as JObject, index, issues);
                if (engine == null)
                    continue;
                var at = result.FindIndex(e => e.Id == engine.Id);
                if (at >= 0)
                    result[at] = engine;
                else
                    result.Add(engine);
            }
            return result;
        }

        private static volatile IReadOnlyList<CliEngine> _current = BuiltIn;

        /// <summary>The list the chat works with: built-in entries plus the user's <c>engines.json</c> as of the last <see cref="Reload"/>.</summary>
        public static IReadOnlyList<CliEngine> Current => _current;

        /// <summary>Reads <c>engines.json</c> from the chat's data folder again and makes the result the current list. Returns the problems found in the file.</summary>
        public static IReadOnlyList<string> Reload(ChatPaths paths)
        {
            _current = Load(paths == null ? null : Path.Combine(paths.Root, UserFileName), out var problems);
            _problems = problems;
            return problems;
        }

        private static volatile IReadOnlyList<string> _problems = new string[0];

        /// <summary>What was wrong in <c>engines.json</c> at the last <see cref="Reload"/> (entries with problems are skipped). Empty when the file is fine or absent.</summary>
        public static IReadOnlyList<string> Problems => _problems;

        /// <summary>Content of the starter <c>engines.json</c>: no engines yet, and an <c>example</c> entry (ignored by the loader) to copy from.</summary>
        public const string StarterFile = @"{
  ""engines"": [],
  ""example"": {
    ""id"": ""my-agent"",
    ""name"": ""My agent"",
    ""executables"": [ ""my-agent.cmd"", ""my-agent.exe"" ],
    ""arguments"": [ ""acp"" ],
    ""npx"": ""my-agent-package"",
    ""env"": { ""MY_AGENT_NO_UPDATE"": ""1"" },
    ""installHint"": ""How to install it."",
    ""signInHint"": ""How to sign in, for example: add MY_AGENT_API_KEY to the environment variables."",
    ""terms"": ""Anything from the provider's terms the user should know."",
    ""apiKeyVariables"": [ ""MY_AGENT_API_KEY"" ],
    ""loginArguments"": [ ""login"" ],
    ""homePage"": ""https://example.com/my-agent""
  }
}
";

        /// <summary>Creates the starter <c>engines.json</c> in the chat's data folder when there is none yet. Returns its path.</summary>
        public static string EnsureUserFile(ChatPaths paths)
        {
            var path = Path.Combine(paths.Root, UserFileName);
            if (!File.Exists(path))
            {
                Directory.CreateDirectory(paths.Root);
                File.WriteAllText(path, StarterFile.Replace("\r\n", "\n"), new System.Text.UTF8Encoding(false));
            }
            return path;
        }

        /// <summary>Name of an engine from the current list (the display-name resolver of <see cref="EngineIds"/>).</summary>
        public static string CurrentName(string id) => Find(_current, id)?.Name;

        /// <summary>The entry with this id in a loaded list; null when there is none.</summary>
        public static CliEngine Find(IEnumerable<CliEngine> catalog, string id) =>
            string.IsNullOrEmpty(id) ? null : catalog?.FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.Ordinal));

        /// <summary>Name for an engine id from the built-in list only; null for anything else. Used where no loaded catalog is at hand.</summary>
        public static string NameOf(string id) => Find(BuiltIn, id)?.Name;

        private static CliEngine ParseUserEntry(JObject entry, int index, List<string> issues)
        {
            string where = UserFileName + " #" + index;
            if (entry == null)
            {
                issues.Add(where + ": not an object");
                return null;
            }

            var id = ((string)entry["id"] ?? "").Trim();
            if (!IdPattern.IsMatch(id))
            {
                issues.Add(where + ": invalid id (use lower-case letters, digits, '-' and '_', up to 32 characters)");
                return null;
            }
            if (Reserved.Contains(id))
            {
                issues.Add(where + ": id \"" + id + "\" is reserved");
                return null;
            }

            var executables = Strings(entry["executables"]);
            var npx = ((string)entry["npx"] ?? "").Trim();
            if (executables.Length == 0 && npx.Length == 0)
            {
                issues.Add(where + ": give at least \"executables\" or \"npx\"");
                return null;
            }
            var badName = executables.FirstOrDefault(e => e == "." || e == ".." || e.IndexOfAny(new[] { '/', '\\', '"', '<', '>', '|', '*', '?', ':' }) >= 0);
            if (badName != null)
            {
                issues.Add(where + ": executable \"" + badName + "\" must be a plain file name");
                return null;
            }
            if (npx.Length > 0 && !Regex.IsMatch(npx, "^(@[a-z0-9][a-z0-9._-]*/)?[a-z0-9][a-z0-9._-]*(@[A-Za-z0-9._-]+)?$"))
            {
                issues.Add(where + ": \"npx\" must be an npm package name, optionally with @version");
                return null;
            }

            var hosts = Strings(entry["hosts"]);
            var badHost = hosts.FirstOrDefault(h => !NodeTrust.IsHostName(h));
            if (badHost != null)
            {
                issues.Add(where + ": host \"" + badHost + "\" must be a plain host name (letters, digits, '.' and '-')");
                return null;
            }

            var environment = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (entry["env"] is JObject env)
            {
                foreach (var property in env.Properties())
                {
                    var value = property.Value.Type == JTokenType.Null ? null : (string)property.Value;
                    if (value != null)
                        environment[property.Name] = value;
                }
            }

            return new CliEngine
            {
                Id = id,
                Name = Text(entry["name"], id),
                Executables = executables,
                Arguments = Strings(entry["arguments"]),
                NpxPackage = npx.Length == 0 ? null : npx,
                Hosts = hosts,
                Environment = environment,
                InstallHint = Text(entry["installHint"], null),
                SignInHint = Text(entry["signInHint"], null),
                Terms = Text(entry["terms"], null),
                ApiKeyVariables = Strings(entry["apiKeyVariables"]),
                LoginArguments = Strings(entry["loginArguments"]),
                LoginInteractive = (bool?)entry["loginInteractive"] ?? false,
                LoginNote = Text(entry["loginNote"], null),
                AuthMethods = entry["authMethods"] == null ? null : Strings(entry["authMethods"]),
                HomePage = Text(entry["homePage"], null),
                FromUser = true,
            };
        }

        private static string Text(JToken token, string fallback)
        {
            var text = ((string)token ?? "").Trim();
            return text.Length == 0 ? fallback : text;
        }

        private static string[] Strings(JToken token)
        {
            if (token is JArray array)
                return array.Select(t => ((string)t ?? "").Trim()).Where(s => s.Length > 0).ToArray();
            var single = ((string)token ?? "").Trim();
            return single.Length == 0 ? new string[0] : new[] { single };
        }
    }
}
