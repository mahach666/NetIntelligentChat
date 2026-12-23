using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Acp;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.Rpc;

namespace NetIntelligentChat.Core.Claude
{
    /// <summary>
    /// Launch of the <c>claude</c> program of the user. The program and its sign-in are used as they are. For this conversation it is started without its own
    /// tools (files, commands, network), without the user's and the project's settings, instructions, hooks, extensions and MCP servers, and with the
    /// application's prompt and tools instead. Nothing of the user's configuration is changed.
    /// </summary>
    public static class ClaudeProfile
    {
        public const string PipeVariable = "NIC_BRIDGE_PIPE";
        public const string SecretVariable = "NIC_BRIDGE_SECRET";

        /// <summary>How the program names the tools of an MCP server: <c>mcp__server__tool</c>, with "_" for the characters it does not accept.</summary>
        public static string ToolPrefix(string server) => "mcp__" + Regex.Replace(server ?? "", "[^A-Za-z0-9_-]", "_") + "__";

        /// <summary>
        /// The program itself behind the npm shim. A <c>.cmd</c> shim runs through the command processor, which re-reads the command line and leaves
        /// one more process between the chat and the program. Anything else is returned as it is.
        /// </summary>
        public static string NativeProgram(string found)
        {
            if (string.IsNullOrEmpty(found) || string.Equals(Path.GetExtension(found), ".exe", StringComparison.OrdinalIgnoreCase))
                return found;
            var native = Path.Combine(Path.GetDirectoryName(found) ?? "", "node_modules", "@anthropic-ai", "claude-code", "bin", "claude.exe");
            return File.Exists(native) ? native : found;
        }

        internal static readonly string[] Efforts = { "low", "medium", "high", "xhigh", "max" };

        /// <summary>Completes the launch of the catalog entry with what the program needs for a conversation in the chat.</summary>
        /// <param name="first">Arguments that come before ours (the npx part). What else the launch has are the user's extra arguments; they go last, so they win.</param>
        internal static void Complete(EngineBuildContext context, EngineLaunch launch, string[] first)
        {
            var folder = context.Paths.EngineRoot(context.Settings.EngineId);
            Directory.CreateDirectory(folder);

            var arguments = new List<string>(first)
            {
                "-p", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose", "--include-partial-messages",
                // No tools, settings, instructions, commands or browser of its own. The empty values are joined to the options: a command processor in between can lose an empty argument.
                "--restricted", "--tools=", "--setting-sources=", "--disable-slash-commands", "--no-chrome", "--strict-mcp-config",
                // questions about tools come to the chat
                "--permission-mode", "manual", "--permission-prompt-tool", "stdio",
                // the chat keeps the history itself
                "--no-session-persistence",
                "--system-prompt-file", Store(folder, "prompt", ".md", ChatPrompts.System(context.Profile, context.Settings.ExtraInstructions)),
            };
            if (!string.IsNullOrEmpty(context.BridgePath))
            {
                arguments.Add("--mcp-config");
                arguments.Add(Store(folder, "tools", ".json", ToolsConfig(context.Profile.ToolServerName, context.BridgePath)));
            }
            var model = (context.Settings.ModelId ?? "").Trim();
            if (model.Length > 0)
            {
                arguments.Add("--model");
                arguments.Add(model);
            }
            // The program refuses to start with a level it does not know.
            var effort = (context.Settings.EffortId ?? "").Trim();
            if (Efforts.Contains(effort))
            {
                arguments.Add("--effort");
                arguments.Add(effort);
            }
            arguments.AddRange(launch.Arguments.Skip(first.Length));
            launch.Arguments = arguments.ToArray();

            var environment = launch.Environment;
            SetDefault(environment, "ENABLE_TOOL_SEARCH", "false"); // its tool search is one of the tools that are off: all tools of the application are listed at once
            SetDefault(environment, "CLAUDE_CODE_DISABLE_AUTO_MEMORY", "1"); // notes from other work do not belong here, and this conversation must not leave any
            // A host started from a terminal of the same program would pass on the marks of that session.
            foreach (var mark in new[] { "CLAUDECODE", "CLAUDE_CODE_ENTRYPOINT", "CLAUDE_CODE_SSE_PORT" })
                SetDefault(environment, mark, null);

            launch.RestrictedByUs = true;
            launch.SystemPromptDelivered = true;
            launch.ModelAppliedByConfig = true;
        }

        private static void SetDefault(IDictionary<string, string> environment, string name, string value)
        {
            if (!environment.ContainsKey(name))
                environment[name] = value;
        }

        /// <summary>The bridge to the application's tools. The pipe name and the secret are references to the environment of the program, not values.</summary>
        internal static string ToolsConfig(string server, string bridgePath) => new JObject
        {
            ["mcpServers"] = new JObject
            {
                [server] = new JObject
                {
                    ["type"] = "stdio",
                    ["command"] = bridgePath,
                    ["args"] = new JArray(),
                    ["env"] = new JObject
                    {
                        [PipeVariable] = "${" + PipeVariable + "}",
                        [SecretVariable] = "${" + SecretVariable + "}",
                    },
                },
            },
        }.ToString(Formatting.Indented);

        /// <summary>
        /// Writes a file named after its content. Several applications (and versions of one) work with the same folder at a time: with one fixed name
        /// one of them could get the prompt or the bridge of another.
        /// </summary>
        private static string Store(string folder, string name, string extension, string content)
        {
            var bytes = new UTF8Encoding(false).GetBytes(content);
            string mark;
            using (var sha = SHA256.Create())
                mark = string.Concat(sha.ComputeHash(bytes).Take(8).Select(b => b.ToString("x2")));
            var path = Path.Combine(folder, name + "-" + mark + extension);
            if (File.Exists(path) && File.ReadAllBytes(path).SequenceEqual(bytes))
                return path;

            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllBytes(temporary, bytes);
            try
            {
                if (File.Exists(path))
                    File.Delete(path); // damaged
                File.Move(temporary, path);
            }
            catch (IOException) when (File.Exists(path))
            {
                File.Delete(temporary); // another application has just written the same content
            }
            return path;
        }
    }
}
