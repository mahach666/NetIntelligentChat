using System;
using System.Collections.Generic;
using System.Linq;
using NetIntelligentChat.Core.Localization;

namespace NetIntelligentChat.Core.Settings
{
    /// <summary>
    /// The model's reasoning effort: how much to "think" before answering. An empty value means do not send, the model decides itself (the default).
    /// The values are those providers accept through an OpenAI-compatible API: low, medium, high and xhigh ("maximum"). Which of them a
    /// particular model accepts depends on the model; if the provider rejects the value, the request goes without it (see <c>BuiltInAgentConnection</c>).
    /// </summary>
    public static class ReasoningEffort
    {
        public const string Auto = "";
        public const string Low = "low";
        public const string Medium = "medium";
        public const string High = "high";
        public const string Max = "xhigh";

        /// <summary>The order in the picker.</summary>
        public static readonly IReadOnlyList<string> All = new[] { Auto, Low, Medium, High, Max };

        /// <summary>The level's name for the screen ("High", not "high"), in the interface language.</summary>
        public static string Title(string value)
        {
            switch (Normalize(value))
            {
                case Low: return Loc.T("Low");
                case Medium: return Loc.T("Medium");
                case High: return Loc.T("High");
                case Max: return Loc.T("Maximum");
                default: return Loc.T("Auto");
            }
        }

        /// <summary>Brings a value from the settings file to a valid one; an unknown value gives empty.</summary>
        public static string Normalize(string value)
        {
            var text = (value ?? "").Trim().ToLowerInvariant();
            return text == Low || text == Medium || text == High || text == Max ? text : Auto;
        }

        // Model families that document the reasoning_effort parameter (OpenAI, gpt-oss on any hosting, Gemini through an OpenAI-compatible
        // API, Grok). The name is taken without the gateway prefix ("openai/gpt-5"). For other models providers do not describe the parameter: the picker
        // is switched on by hand ("Always show the effort picker").
        private static readonly string[] Markers =
        {
            "o1", "o3", "o4", "gpt-5", "gpt-6", "gpt-oss", "codex", "grok-3-mini", "grok-4", "gemini-2.5", "gemini-3", "gemini-4",
        };

        /// <summary>Whether the model looks like a reasoning one, by name. The heuristic only decides whether the effort picker is shown by default.</summary>
        public static bool Likely(string model)
        {
            var text = (model ?? "").Trim().ToLowerInvariant();
            if (text.Length == 0)
                return false;
            var name = text.Substring(text.LastIndexOf('/') + 1);
            return Markers.Any(marker => marker.Length <= 2
                ? name == marker || name.StartsWith(marker + "-", StringComparison.Ordinal) || name.StartsWith(marker + "_", StringComparison.Ordinal)
                : name.Contains(marker));
        }

        /// <summary>Which field and value to use to ask the provider for the effort. null: do not send it to this provider.</summary>
        public static EffortRequest RequestFor(string baseUrl, string effort)
        {
            var value = Normalize(effort);
            if (value.Length == 0)
                return null;
            var host = HostOf(baseUrl);
            if (host.EndsWith("openrouter.ai", StringComparison.Ordinal))
                return new EffortRequest(true, value); // OpenRouter's field is nested: reasoning.effort
            if (host.EndsWith("googleapis.com", StringComparison.Ordinal) && value == Max)
                return new EffortRequest(false, High); // Gemini through an OpenAI-compatible API knows low, medium, high
            return new EffortRequest(false, value);
        }

        private static string HostOf(string baseUrl) =>
            Uri.TryCreate((baseUrl ?? "").Trim(), UriKind.Absolute, out var uri) ? uri.Host.ToLowerInvariant() : "";
    }

    /// <summary>How to send the effort in the chat/completions request body.</summary>
    public sealed class EffortRequest
    {
        public EffortRequest(bool nested, string value)
        {
            Nested = nested;
            Value = value;
        }

        /// <summary>true: the field <c>reasoning: { effort }</c> (OpenRouter); false: the field <c>reasoning_effort</c> (OpenAI and compatible).</summary>
        public bool Nested { get; }

        public string Value { get; }

        public void ApplyTo(Newtonsoft.Json.Linq.JObject body)
        {
            if (Nested)
                body["reasoning"] = new Newtonsoft.Json.Linq.JObject { ["effort"] = Value };
            else
                body["reasoning_effort"] = Value;
        }
    }
}
