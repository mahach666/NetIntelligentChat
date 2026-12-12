using System;
using System.Collections.Generic;
using NetIntelligentChat.Core.Localization;

namespace NetIntelligentChat.Core.Settings
{
    /// <summary>Готовые адреса популярных провайдеров с OpenAI-совместимым API. Адрес можно изменить, пресет только подставляет его в форму.</summary>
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

        /// <summary>Пояснение к шаблону на языке интерфейса.</summary>
        public string Note => _note == null ? null : Loc.T(_note);

        /// <summary>Заголовок с идентификатором беседы, которого провайдер требует в каждом запросе (у OpenCode x-opencode-session). Чат подставляет его сам.</summary>
        public string SessionHeader { get; }

        /// <summary>Узел (и его поддомены), для адресов которого шлётся <see cref="SessionHeader"/>.</summary>
        public string SessionHeaderHost { get; }

        /// <summary>
        /// Заголовок с идентификатором беседы для адреса API: по узлу, а не по выбранному шаблону, чтобы он ушёл и тогда,
        /// когда адрес вписан вручную. null: провайдеру заголовок не нужен.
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

        public static IReadOnlyList<ProviderPreset> All { get; } = new[]
        {
            new ProviderPreset("OpenAI", "https://api.openai.com/v1", true),
            new ProviderPreset("Anthropic (Claude)", "https://api.anthropic.com/v1", true, Loc.K("Слой совместимости с OpenAI; часть возможностей Claude через него недоступна.")),
            new ProviderPreset("Google Gemini", "https://generativelanguage.googleapis.com/v1beta/openai", true, Loc.K("Слой совместимости с OpenAI.")),
            new ProviderPreset("DeepSeek", "https://api.deepseek.com", true),
            new ProviderPreset("OpenRouter", "https://openrouter.ai/api/v1", true, Loc.K("Один ключ ко многим моделям.")),
            new ProviderPreset("OpenCode Go", "https://opencode.ai/zen/go/v1", true,
                Loc.K("Подписка OpenCode Go: ключ из консоли OpenCode. Заголовок x-opencode-session чат отправляет сам."),
                "x-opencode-session", "opencode.ai"),
            new ProviderPreset("OpenCode Zen", "https://opencode.ai/zen/v1", true,
                Loc.K("Оплата по использованию. Бесплатные модели Zen дают ошибку лимита; для подписки Go выберите шаблон «OpenCode Go»."),
                "x-opencode-session", "opencode.ai"),
            new ProviderPreset("Groq", "https://api.groq.com/openai/v1", true),
            new ProviderPreset("Mistral", "https://api.mistral.ai/v1", true),
            new ProviderPreset("Ollama (локально)", "http://localhost:11434/v1", false, Loc.K("Модель должна поддерживать инструменты (tools).")),
            new ProviderPreset("LM Studio (локально)", "http://localhost:1234/v1", false),
        };
    }
}
