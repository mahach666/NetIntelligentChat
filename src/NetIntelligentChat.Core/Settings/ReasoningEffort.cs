using System;
using System.Collections.Generic;
using System.Linq;
using NetIntelligentChat.Core.Localization;

namespace NetIntelligentChat.Core.Settings
{
    /// <summary>
    /// Усилие рассуждения модели: сколько «думать» перед ответом. Пустое значение — не отправлять, модель решает сама (так по умолчанию).
    /// Значения те, что принимают провайдеры по OpenAI-совместимому API: low, medium, high и xhigh («максимальное»). Какие из них принимает
    /// конкретная модель, зависит от модели; если провайдер отклонил значение, запрос уходит без него (см. <c>BuiltInAgentConnection</c>).
    /// </summary>
    public static class ReasoningEffort
    {
        public const string Auto = "";
        public const string Low = "low";
        public const string Medium = "medium";
        public const string High = "high";
        public const string Max = "xhigh";

        /// <summary>Порядок в списке выбора.</summary>
        public static readonly IReadOnlyList<string> All = new[] { Auto, Low, Medium, High, Max };

        /// <summary>Название уровня для экрана («Высокое», а не «high»), на языке интерфейса.</summary>
        public static string Title(string value)
        {
            switch (Normalize(value))
            {
                case Low: return Loc.T("Низкое");
                case Medium: return Loc.T("Среднее");
                case High: return Loc.T("Высокое");
                case Max: return Loc.T("Максимальное");
                default: return Loc.T("Авто");
            }
        }

        /// <summary>Приводит значение из файла настроек к одному из допустимых; незнакомое даёт пустое.</summary>
        public static string Normalize(string value)
        {
            var text = (value ?? "").Trim().ToLowerInvariant();
            return text == Low || text == Medium || text == High || text == Max ? text : Auto;
        }

        // Семейства моделей, у которых документирован параметр reasoning_effort (OpenAI, gpt-oss в любом хостинге, Gemini через OpenAI-совместимый
        // API, Grok). Имя берётся без префикса шлюза («openai/gpt-5»). У остальных моделей параметр провайдеры не описывают: выбор для них
        // включается вручную («Всегда показывать выбор усилия»).
        private static readonly string[] Markers =
        {
            "o1", "o3", "o4", "gpt-5", "gpt-6", "gpt-oss", "codex", "grok-3-mini", "grok-4", "gemini-2.5", "gemini-3", "gemini-4",
        };

        /// <summary>Похожа ли модель на рассуждающую: по имени. Эвристика только решает, показывать ли выбор усилия по умолчанию.</summary>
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

        /// <summary>Каким полем и каким значением просить усилие у провайдера. null: этому провайдеру не отправлять.</summary>
        public static EffortRequest RequestFor(string baseUrl, string effort)
        {
            var value = Normalize(effort);
            if (value.Length == 0)
                return null;
            var host = HostOf(baseUrl);
            if (host.EndsWith("openrouter.ai", StringComparison.Ordinal))
                return new EffortRequest(true, value); // у OpenRouter поле вложенное: reasoning.effort
            if (host.EndsWith("googleapis.com", StringComparison.Ordinal) && value == Max)
                return new EffortRequest(false, High); // Gemini через OpenAI-совместимый API знает low, medium, high
            return new EffortRequest(false, value);
        }

        private static string HostOf(string baseUrl) =>
            Uri.TryCreate((baseUrl ?? "").Trim(), UriKind.Absolute, out var uri) ? uri.Host.ToLowerInvariant() : "";
    }

    /// <summary>Как отправить усилие в теле запроса chat/completions.</summary>
    public sealed class EffortRequest
    {
        public EffortRequest(bool nested, string value)
        {
            Nested = nested;
            Value = value;
        }

        /// <summary>true: поле <c>reasoning: { effort }</c> (OpenRouter); false: поле <c>reasoning_effort</c> (OpenAI и совместимые).</summary>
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
