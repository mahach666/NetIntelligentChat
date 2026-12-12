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
    }

    public sealed class AcpModelChoice
    {
        public string Id { get; set; }
        public string Name { get; set; }
    }

    public sealed class AcpInitializeResult
    {
        public int ProtocolVersion { get; set; }
        public string AgentName { get; set; }
        public string AgentVersion { get; set; }

        /// <summary>The engine requires authentication before creating a session.</summary>
        public string[] AuthMethods { get; set; } = new string[0];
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
