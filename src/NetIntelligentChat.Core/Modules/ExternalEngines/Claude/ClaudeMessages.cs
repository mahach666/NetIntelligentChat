using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Acp;
using NetIntelligentChat.Core.Localization;

namespace NetIntelligentChat.Core.Claude
{
    /// <summary>What the program says about itself in the answer to <c>initialize</c>: version, models and whose account it works with.</summary>
    public sealed class ClaudeInfo
    {
        public string Version { get; private set; }
        public AcpModelChoice[] Models { get; private set; } = new AcpModelChoice[0];

        /// <summary>false: there is neither an account nor a key, the first message would fail.</summary>
        public bool SignedIn { get; private set; }

        /// <summary>The environment variable or setting the API key comes from; null: no key is used.</summary>
        public string KeySource { get; private set; }

        public string Email { get; private set; }
        public string Plan { get; private set; }

        public static ClaudeInfo Parse(JObject answer)
        {
            var account = answer?["account"] as JObject ?? new JObject();
            var token = ClaudeJson.Text(account["tokenSource"]);
            var key = ClaudeJson.Text(account["apiKeySource"]);
            var provider = ClaudeJson.Text(account["apiProvider"]);
            key = string.IsNullOrEmpty(key) || key == "none" ? null : key;
            var models = (answer?["models"] as JArray ?? new JArray()).OfType<JObject>()
                .Select(m => new AcpModelChoice
                {
                    Id = ClaudeJson.Text(m["value"]),
                    Name = ClaudeJson.Text(m["displayName"]),
                    Description = ClaudeJson.Text(m["description"]),
                    Efforts = ClaudeJson.Flag(m["supportsEffort"])
                        ? (m["supportedEffortLevels"] as JArray ?? new JArray()).Select(ClaudeJson.Text).Where(e => ClaudeProfile.Efforts.Contains(e)).ToArray()
                        : new string[0],
                })
                .Where(m => !string.IsNullOrWhiteSpace(m.Id)).ToArray();
            return new ClaudeInfo
            {
                Version = ClaudeJson.Text(answer?["claude_code_version"]),
                Models = models,
                KeySource = key,
                Email = ClaudeJson.Text(account["email"]),
                Plan = ClaudeJson.Text(account["subscriptionType"]),
                // Only a clear "none" counts as signed out: a cloud provider (Bedrock, Vertex) has its own credentials, and a program that does not say is asked for real.
                SignedIn = token != "none" || key != null || (provider != null && provider != "firstParty"),
            };
        }

        /// <summary>The row of the model list that stands for the program's own choice, or null.</summary>
        internal static string DefaultModel(IEnumerable<string> models) => models.Contains(Default) ? Default : null;

        internal const string Default = "default";

        /// <summary>Whose account answers, for the settings window; empty when the program does not say.</summary>
        public string DescribeAccount()
        {
            if (KeySource != null)
                return Loc.F("It works with an API key ({0}).", KeySource);
            var parts = new[] { Email, Plan }.Where(p => !string.IsNullOrWhiteSpace(p)).ToArray();
            return parts.Length == 0 ? "" : Loc.F("It works with your account: {0}.", string.Join(", ", parts));
        }
    }

    /// <summary>The end of one answer (message of type <c>result</c>).</summary>
    public sealed class ClaudeTurnResult
    {
        /// <summary>The reason in the terms of the chat: end_turn, max_tokens, refusal, max_turn_requests or cancelled. Null for a failure.</summary>
        public string StopReason { get; private set; }

        /// <summary>The program's own text of the failure; null: the answer is complete.</summary>
        public string Error { get; private set; }

        public static ClaudeTurnResult Parse(JObject message, bool interrupted)
        {
            var end = ClaudeJson.Text(message["terminal_reason"]) ?? "";
            var subtype = ClaudeJson.Text(message["subtype"]) ?? "";
            var failed = ClaudeJson.Flag(message["is_error"]) || subtype.StartsWith("error", StringComparison.Ordinal);
            if (end.StartsWith("aborted", StringComparison.Ordinal) || (failed && interrupted))
                return new ClaudeTurnResult { StopReason = "cancelled" };
            if (subtype == "error_max_turns")
                return new ClaudeTurnResult { StopReason = "max_turn_requests" };
            if (failed)
            {
                var text = ClaudeJson.Text(message["result"]);
                if (string.IsNullOrWhiteSpace(text))
                    text = string.Join("\n", (message["errors"] as JArray ?? new JArray()).Select(ClaudeJson.Text).Where(t => !string.IsNullOrWhiteSpace(t)));
                return new ClaudeTurnResult { Error = string.IsNullOrWhiteSpace(text) ? subtype : text };
            }
            var stop = ClaudeJson.Text(message["stop_reason"]);
            return new ClaudeTurnResult { StopReason = stop == "max_tokens" || stop == "refusal" ? stop : "end_turn" };
        }
    }

    internal static class ClaudeTexts
    {
        /// <summary>The failure kind the program puts next to the text when the account or the key is not accepted.</summary>
        public const string AuthenticationFailed = "authentication_failed";

        /// <summary>
        /// The message for the program. It takes a line that starts with "/" for a command of its own and answers "unknown command" instead of asking the
        /// model; an empty line in front keeps the text a message.
        /// </summary>
        public static JArray Content(string text, IEnumerable<Mcp.ToolImage> images)
        {
            var content = new JArray(new JObject { ["type"] = "text", ["text"] = text.StartsWith("/", StringComparison.Ordinal) ? "\n" + text : text });
            foreach (var image in images ?? new Mcp.ToolImage[0])
            {
                content.Add(new JObject
                {
                    ["type"] = "image",
                    ["source"] = new JObject { ["type"] = "base64", ["media_type"] = image.MimeType, ["data"] = Convert.ToBase64String(image.Data) },
                });
            }
            return content;
        }
    }
}