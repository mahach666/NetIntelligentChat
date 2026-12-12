using System;
using Newtonsoft.Json.Linq;

namespace NetIntelligentChat.Core.Tools
{
    /// <summary>A tool exception with a text for the model: it goes into the result as an error and does not break the conversation.</summary>
    public sealed class ToolFailure : Exception
    {
        public ToolFailure(string message, bool declined = false) : base(message)
        {
            Declined = declined;
        }

        /// <summary>The reason for a refusal: the user did not confirm the action. In the chat window this is not an error.</summary>
        public bool Declined { get; }
    }

    /// <summary>Parsing of tool arguments.</summary>
    public static class ToolArgs
    {
        public static string Required(JObject args, string name)
        {
            var value = (string)args[name];
            if (string.IsNullOrWhiteSpace(value))
                throw new ToolFailure("Missing argument “" + name + "”.");
            return value;
        }

        public static string Optional(JObject args, string name) => (string)args[name];

        public static int Int(JObject args, string name, int fallback, int min, int max)
        {
            var token = args[name];
            if (token == null || token.Type == JTokenType.Null)
                return fallback;
            int value;
            if (token.Type == JTokenType.Integer || token.Type == JTokenType.Float)
                value = (int)Math.Max(int.MinValue, Math.Min(int.MaxValue, (double)token));
            else if (!int.TryParse((string)token, out value))
                throw new ToolFailure("Argument “" + name + "” must be a number.");
            return Math.Max(min, Math.Min(max, value));
        }

        public static bool Bool(JObject args, string name, bool fallback = false)
        {
            var token = args[name];
            if (token == null || token.Type == JTokenType.Null)
                return fallback;
            return token.Type == JTokenType.Boolean ? (bool)token : string.Equals((string)token, "true", StringComparison.OrdinalIgnoreCase);
        }

        public static JObject Schema(JObject properties, params string[] required) => new JObject
        {
            ["type"] = "object",
            ["properties"] = properties,
            ["required"] = new JArray(required),
        };

        public static JObject Str(string description) => new JObject { ["type"] = "string", ["description"] = description };
        public static JObject Num(string description) => new JObject { ["type"] = "integer", ["description"] = description };
        public static JObject Flag(string description) => new JObject { ["type"] = "boolean", ["description"] = description };
    }
}
