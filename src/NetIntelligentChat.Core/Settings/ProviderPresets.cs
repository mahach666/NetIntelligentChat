using System.Collections.Generic;

namespace NetIntelligentChat.Core.Settings
{
    /// <summary>Готовые адреса популярных провайдеров с OpenAI-совместимым API. Адрес можно изменить, пресет только подставляет его в форму.</summary>
    public sealed class ProviderPreset
    {
        public ProviderPreset(string name, string baseUrl, bool needsKey, string note = null)
        {
            Name = name;
            BaseUrl = baseUrl;
            NeedsKey = needsKey;
            Note = note;
        }

        public string Name { get; }
        public string BaseUrl { get; }
        public bool NeedsKey { get; }
        public string Note { get; }

        public static IReadOnlyList<ProviderPreset> All { get; } = new[]
        {
            new ProviderPreset("OpenAI", "https://api.openai.com/v1", true),
            new ProviderPreset("Anthropic (Claude)", "https://api.anthropic.com/v1", true, "Слой совместимости с OpenAI; часть возможностей Claude через него недоступна."),
            new ProviderPreset("Google Gemini", "https://generativelanguage.googleapis.com/v1beta/openai", true, "Слой совместимости с OpenAI."),
            new ProviderPreset("DeepSeek", "https://api.deepseek.com", true),
            new ProviderPreset("OpenRouter", "https://openrouter.ai/api/v1", true, "Один ключ ко многим моделям."),
            new ProviderPreset("OpenCode Zen", "https://opencode.ai/zen/v1", true),
            new ProviderPreset("Groq", "https://api.groq.com/openai/v1", true),
            new ProviderPreset("Mistral", "https://api.mistral.ai/v1", true),
            new ProviderPreset("Ollama (локально)", "http://localhost:11434/v1", false, "Модель должна поддерживать инструменты (tools)."),
            new ProviderPreset("LM Studio (локально)", "http://localhost:1234/v1", false),
        };
    }
}
