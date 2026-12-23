using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace NetIntelligentChat.Core.Acp
{
    /// <summary>The description of an MCP server for session/new (the stdio transport).</summary>
    public sealed class AcpMcpServer
    {
        public string Name { get; set; }
        public string Command { get; set; }
        public string[] Args { get; set; } = new string[0];
        public IDictionary<string, string> Env { get; set; } = new Dictionary<string, string>();

        public JObject ToJson() => new JObject
        {
            ["name"] = Name,
            ["command"] = Command,
            ["args"] = new JArray(Args),
            ["env"] = new JArray(Env.Select(kv => new JObject { ["name"] = kv.Key, ["value"] = kv.Value })),
        };
    }

    public sealed class AcpSessionInfo
    {
        public string SessionId { get; set; }

        /// <summary>The models the engine offered in the session/new answer (an unstable ACP extension, may be absent).</summary>
        public AcpModelChoice[] Models { get; set; } = new AcpModelChoice[0];

        public string CurrentModelId { get; set; }

        /// <summary>
        /// Set when the models come from a session option (<c>configOptions</c> entry of category "model", the stable ACP way) instead of the older
        /// <c>models</c> list: the model is then chosen with <c>session/set_config_option</c> for this option.
        /// </summary>
        public string ModelOptionId { get; set; }

        /// <summary>The session option of category "thought_level" (the reasoning effort); null: the engine has none.</summary>
        public string EffortOptionId { get; set; }

        /// <summary>The values of <see cref="EffortOptionId"/> for the model in use; they change with the model.</summary>
        public Chat.EngineChoice[] Efforts { get; set; } = new Chat.EngineChoice[0];

        public string CurrentEffortId { get; set; }

        /// <summary>A copy to change: the connection replaces the whole object, so a reader never sees a half-changed one.</summary>
        public AcpSessionInfo Copy() => (AcpSessionInfo)MemberwiseClone();
    }

    public sealed class AcpModelChoice
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Description { get; set; }

        /// <summary>Reasoning efforts of this model; empty: it has none; null: the engine does not tell them per model.</summary>
        public string[] Efforts { get; set; }

        public Chat.EngineModel ToEngineModel() => new Chat.EngineModel
        {
            Id = Id,
            Name = Name,
            Description = Description,
            Efforts = Efforts?.Select(e => new Chat.EngineChoice { Id = e }).ToArray(),
        };
    }

    /// <summary>What a sign-in method of an engine asks the user to do.</summary>
    public enum AcpAuthKind
    {
        /// <summary>The engine runs its own flow when the client calls <c>authenticate</c>: usually a login page in the browser.</summary>
        Browser,

        /// <summary>The user signs in in a console: the engine's program is started with the method's arguments (or with the method's own command).</summary>
        Terminal,

        /// <summary>The engine wants a key in an environment variable; there is nothing for the chat to run, the user sets the variable.</summary>
        ApiKey,
    }

    /// <summary>How an engine can be signed in (entry of <c>authMethods</c> in the initialize response).</summary>
    public sealed class AcpAuthMethod
    {
        public const string AgentType = "agent";
        public const string TerminalType = "terminal";

        public string Id { get; set; }
        public string Name { get; set; }
        public string Description { get; set; }

        /// <summary><c>agent</c> (the client calls <c>authenticate</c> and the engine runs its own flow), <c>terminal</c> (the client runs the program with <see cref="Args"/> in a console) or another type the client does not handle.</summary>
        public string Type { get; set; } = AgentType;

        /// <summary>Extra arguments for <c>terminal</c> methods.</summary>
        public string[] Args { get; set; } = new string[0];

        /// <summary>Extra environment for <c>terminal</c> methods.</summary>
        public IDictionary<string, string> Env { get; set; } = new Dictionary<string, string>();

        /// <summary>
        /// A program of its own for the console sign-in (the <c>terminal-auth</c> hint some engines put into the method's <c>_meta</c>, for example
        /// the native Copilot program). Null: the program that the engine was started with, plus <see cref="Args"/>.
        /// </summary>
        public string Command { get; set; }

        /// <summary>The engine says the method needs a secret from an environment variable or an API key (so it is never run on its own).</summary>
        public bool NeedsKey { get; set; }

        /// <summary>Names of environment variables the method mentions, for the hint to the user.</summary>
        public string[] Variables { get; set; } = new string[0];

        public bool IsAgent => string.Equals(Type, AgentType, StringComparison.OrdinalIgnoreCase);
        public bool IsTerminal => string.Equals(Type, TerminalType, StringComparison.OrdinalIgnoreCase);

        public AcpAuthKind Kind => NeedsKey ? AcpAuthKind.ApiKey : IsTerminal ? AcpAuthKind.Terminal : AcpAuthKind.Browser;
    }

    /// <summary>Which sign-in method the chat runs when the user presses Sign in or the engine answers with "authentication required".</summary>
    public static class AcpAuthChoice
    {
        /// <summary>The first method that opens a login page by itself. Methods that need a key are never chosen: the engine's own flow would fail with "variable not set".</summary>
        public static AcpAuthMethod Browser(IEnumerable<AcpAuthMethod> methods) =>
            (methods ?? Enumerable.Empty<AcpAuthMethod>()).FirstOrDefault(m => m.Kind == AcpAuthKind.Browser);

        /// <summary>The first method that is done in a console.</summary>
        public static AcpAuthMethod Terminal(IEnumerable<AcpAuthMethod> methods) =>
            (methods ?? Enumerable.Empty<AcpAuthMethod>()).FirstOrDefault(m => m.Kind == AcpAuthKind.Terminal);

        /// <summary>The methods that need a key, for the message that tells the user which variable to set.</summary>
        public static AcpAuthMethod[] Keys(IEnumerable<AcpAuthMethod> methods) =>
            (methods ?? Enumerable.Empty<AcpAuthMethod>()).Where(m => m.Kind == AcpAuthKind.ApiKey).ToArray();
    }

    public sealed class AcpInitializeResult
    {
        public int ProtocolVersion { get; set; }
        public string AgentName { get; set; }
        public string AgentVersion { get; set; }

        /// <summary>Identifiers of the sign-in methods the engine offers (empty: it needs no sign-in or does not say).</summary>
        public string[] AuthMethods { get; set; } = new string[0];

        /// <summary>The engine advertised <c>agentCapabilities.quota</c>: it answers <c>quota/status</c> and sends <c>quota/status_update</c>.</summary>
        public bool SupportsQuota { get; set; }

        /// <summary>The same methods with their type and parameters.</summary>
        public AcpAuthMethod[] AuthMethodDetails { get; set; } = new AcpAuthMethod[0];
    }

    /// <summary>The decision on a permission request: the chosen option or cancel (optionId = null).</summary>
    public sealed class AcpPermissionDecision
    {
        public string OptionId { get; set; }

        public static AcpPermissionDecision Select(string optionId) => new AcpPermissionDecision { OptionId = optionId };

        public static AcpPermissionDecision Cancel() => new AcpPermissionDecision();
    }

    public enum AcpUpdateKind
    {
        AgentMessage,
        AgentThought,
        UserMessage,
        ToolCall,
        ToolCallUpdate,
        Plan,

        /// <summary>The session options changed (<c>config_option_update</c>); <see cref="AcpUpdate.ConfigOptions"/> has the full list.</summary>
        ConfigOptions,
        Other,
    }

    /// <summary>A parsed session/update notification.</summary>
    public sealed class AcpUpdate
    {
        public AcpUpdateKind Kind { get; set; }
        public string Type { get; set; }

        /// <summary>The text of an answer or thought fragment; for a tool call, the text content if there is any.</summary>
        public string Text { get; set; }

        public string ToolCallId { get; set; }
        public string Title { get; set; }
        public string ToolKind { get; set; }

        /// <summary>pending, in_progress, completed, failed.</summary>
        public string Status { get; set; }

        public string RawInput { get; set; }

        /// <summary>The <c>configOptions</c> of a <see cref="AcpUpdateKind.ConfigOptions"/> update, as the engine sent them.</summary>
        public JToken ConfigOptions { get; set; }
    }

    public static class AcpUpdateParser
    {
        public static AcpUpdate Parse(JToken updateToken)
        {
            var update = updateToken as JObject ?? new JObject();
            var type = (string)update["sessionUpdate"];
            var result = new AcpUpdate { Type = type, Kind = AcpUpdateKind.Other };
            switch (type)
            {
                case "agent_message_chunk":
                    result.Kind = AcpUpdateKind.AgentMessage;
                    result.Text = TextOf(update["content"]);
                    break;
                case "agent_thought_chunk":
                    result.Kind = AcpUpdateKind.AgentThought;
                    result.Text = TextOf(update["content"]);
                    break;
                case "user_message_chunk":
                    result.Kind = AcpUpdateKind.UserMessage;
                    result.Text = TextOf(update["content"]);
                    break;
                case "tool_call":
                case "tool_call_update":
                    result.Kind = type == "tool_call" ? AcpUpdateKind.ToolCall : AcpUpdateKind.ToolCallUpdate;
                    result.ToolCallId = (string)update["toolCallId"];
                    result.Title = (string)update["title"];
                    result.ToolKind = (string)update["kind"];
                    result.Status = (string)update["status"];
                    result.RawInput = update["rawInput"]?.ToString(Newtonsoft.Json.Formatting.None);
                    result.Text = TextOf(update["content"]);
                    break;
                case "plan":
                    result.Kind = AcpUpdateKind.Plan;
                    break;
                case "config_option_update":
                    result.Kind = AcpUpdateKind.ConfigOptions;
                    result.ConfigOptions = update["configOptions"];
                    break;
            }
            return result;
        }

        /// <summary>Extracts the text from an ACP content block: {type:text,text}, an array of blocks or the wrapper {type:content,content:{...}}.</summary>
        public static string TextOf(JToken content)
        {
            switch (content)
            {
                case null:
                    return null;
                case JArray array:
                    var parts = array.Select(TextOf).Where(t => !string.IsNullOrEmpty(t)).ToArray();
                    return parts.Length == 0 ? null : string.Join("\n", parts);
                case JObject obj:
                    var type = (string)obj["type"];
                    if (type == "text")
                        return (string)obj["text"];
                    if (type == "content")
                        return TextOf(obj["content"]);
                    return null;
                default:
                    return null;
            }
        }
    }
}
