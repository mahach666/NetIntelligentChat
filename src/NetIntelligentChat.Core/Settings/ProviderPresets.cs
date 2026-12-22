using System;
using System.Collections.Generic;
using System.Linq;
using NetIntelligentChat.Core.Localization;

namespace NetIntelligentChat.Core.Settings
{
    /// <summary>Ready-made addresses of popular providers with an OpenAI-compatible API. The address can be changed; a preset only fills it into the form.</summary>
    public sealed class ProviderPreset
    {
        public ProviderPreset(string name, string baseUrl, bool needsKey, string note = null, string sessionHeader = null, string sessionHeaderHost = null)
        {
            Name = name;
            BaseUrl = baseUrl;
            NeedsKey = needsKey;
            _note = note;
            SessionHeader = sessionHeader;
            SessionHeaderHost = sessionHeaderHost;
        }

        public string Name { get; }
        public string BaseUrl { get; }
        public bool NeedsKey { get; }
        private readonly string _note;

        /// <summary>An explanation of the preset in the interface language.</summary>
        public string Note => _note == null ? null : Loc.T(_note);

        /// <summary>A header with the conversation id that the provider requires in every request (OpenCode's x-opencode-session). The chat fills it in itself.</summary>
        public string SessionHeader { get; }

        /// <summary>The host (and its subdomains) whose addresses get the <see cref="SessionHeader"/>.</summary>
        public string SessionHeaderHost { get; }

        /// <summary>
        /// The header with the conversation id for an API address: decided by the host, not by the selected preset, so that it is sent
        /// even when the address was typed by hand. null: the provider needs no header.
        /// </summary>
        public static string SessionHeaderFor(string baseUrl)
        {
            if (!Uri.TryCreate((baseUrl ?? "").Trim(), UriKind.Absolute, out var uri))
                return null;
            foreach (var preset in All)
            {
                if (preset.SessionHeader == null || preset.SessionHeaderHost == null)
                    continue;
                var host = preset.SessionHeaderHost;
                if (uri.Host.Equals(host, StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith("." + host, StringComparison.OrdinalIgnoreCase))
                    return preset.SessionHeader;
            }
            return null;
        }

        /// <summary>The preset an API address was filled in from, so that the form can show it as chosen; null: the address belongs to none of them.</summary>
        public static ProviderPreset ForAddress(string baseUrl)
        {
            var address = (baseUrl ?? "").Trim().TrimEnd('/');
            return address.Length == 0 ? null : All.FirstOrDefault(p => string.Equals(p.BaseUrl, address, StringComparison.OrdinalIgnoreCase));
        }

        public static IReadOnlyList<ProviderPreset> All { get; } = new[]
        {
            new ProviderPreset("OpenAI", "https://api.openai.com/v1", true),
            new ProviderPreset("Anthropic (Claude)", "https://api.anthropic.com/v1", true, Loc.K("OpenAI compatibility layer; some Claude features are not available through it.")),
            new ProviderPreset("Google Gemini", "https://generativelanguage.googleapis.com/v1beta/openai", true, Loc.K("OpenAI compatibility layer.")),
            new ProviderPreset("DeepSeek", "https://api.deepseek.com", true),
            new ProviderPreset("OpenRouter", "https://openrouter.ai/api/v1", true, Loc.K("One key for many models.")),
            new ProviderPreset("OpenCode Go", "https://opencode.ai/zen/go/v1", true,
                Loc.K("OpenCode Go subscription: the key comes from the OpenCode console. The chat sends the x-opencode-session header itself."),
                "x-opencode-session", "opencode.ai"),
            new ProviderPreset("OpenCode Zen", "https://opencode.ai/zen/v1", true,
                Loc.K("Pay as you go. Free Zen models return a limit error; for a Go subscription choose the “OpenCode Go” template."),
                "x-opencode-session", "opencode.ai"),
            new ProviderPreset("Groq", "https://api.groq.com/openai/v1", true),
            new ProviderPreset("Mistral", "https://api.mistral.ai/v1", true),
            new ProviderPreset("Ollama (localhost)", "http://localhost:11434/v1", false, Loc.K("The model must support tools.")),
            new ProviderPreset("LM Studio (localhost)", "http://localhost:1234/v1", false),
        };
    }
}
