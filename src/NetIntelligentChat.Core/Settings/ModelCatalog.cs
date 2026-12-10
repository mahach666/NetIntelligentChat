using System;
using System.Collections.Generic;
using System.Linq;

namespace NetIntelligentChat.Core.Settings
{
    /// <summary>Модель в окне выбора: провайдер, имя и признак того, что она выбрана сейчас.</summary>
    public sealed class ModelChoice
    {
        public string ProviderId { get; set; }
        public string ProviderName { get; set; }
        public string Model { get; set; }
        public bool Active { get; set; }
    }

    /// <summary>Провайдер в окне выбора модели с отфильтрованным списком его моделей.</summary>
    public sealed class ProviderChoices
    {
        public string ProviderId { get; set; }
        public string ProviderName { get; set; }
        public bool ActiveProvider { get; set; }

        /// <summary>У провайдера нет сохранённого списка моделей: пользователю предлагают его обновить.</summary>
        public bool NoModels { get; set; }

        public List<ModelChoice> Models { get; set; } = new List<ModelChoice>();
    }

    /// <summary>
    /// Список провайдеров и моделей для окна выбора с поиском. Список провайдера — его сохранённые модели плюс последняя выбранная
    /// (её могли ввести вручную). Активной считается пара «активный провайдер — модель из настроек».
    /// </summary>
    public static class ModelCatalog
    {
        // Признаки моделей, которые не ведут беседу: векторы, речь, картинки, видео. У многих провайдеров они в том же списке /models.
        private static readonly string[] NotChatMarkers =
        {
            "embed", "embedding", "whisper", "tts", "dall-e", "image", "imagine", "video", "veo-", "seedance", "transcribe",
            "moderation", "rerank", "decision", "nano-banana", "bge-", "voyage-", "realtime", "-live-",
        };

        /// <summary>Оставляет модели, пригодные для беседы. Если после отбора ничего не осталось, возвращает список как есть (имя всегда можно ввести вручную).</summary>
        public static List<string> OnlyChatModels(IEnumerable<string> models)
        {
            var all = (models ?? Enumerable.Empty<string>()).ToList();
            var chat = all.Where(IsChatModel).ToList();
            return chat.Count > 0 ? chat : all;
        }

        public static bool IsChatModel(string id)
        {
            if (string.IsNullOrWhiteSpace(id))
                return false;
            foreach (var marker in NotChatMarkers)
            {
                if (id.IndexOf(marker, StringComparison.OrdinalIgnoreCase) >= 0)
                    return false;
            }
            return true;
        }

        public static List<ProviderChoices> Build(ChatSettings settings, string filter)
        {
            var text = (filter ?? "").Trim();
            var result = new List<ProviderChoices>();
            var activeId = settings.BuiltIn.Id;

            foreach (var provider in settings.Providers)
            {
                var names = new List<string>();
                var isActive = provider.Id == activeId;
                if (isActive && !string.IsNullOrWhiteSpace(settings.ModelId))
                    names.Add(settings.ModelId.Trim());
                else if (!string.IsNullOrWhiteSpace(provider.LastModel))
                    names.Add(provider.LastModel.Trim());
                foreach (var model in provider.Models ?? new List<string>())
                {
                    if (!string.IsNullOrWhiteSpace(model) && !names.Contains(model.Trim(), StringComparer.Ordinal))
                        names.Add(model.Trim());
                }

                var providerMatches = text.Length > 0 && Contains(provider.Name, text);
                var shown = names.Where(n => text.Length == 0 || providerMatches || Contains(n, text)).ToList();
                if (text.Length > 0 && shown.Count == 0 && !providerMatches)
                    continue;

                result.Add(new ProviderChoices
                {
                    ProviderId = provider.Id,
                    ProviderName = string.IsNullOrWhiteSpace(provider.Name) ? "Провайдер" : provider.Name,
                    ActiveProvider = isActive,
                    NoModels = names.Count == 0,
                    Models = shown.Select(n => new ModelChoice
                    {
                        ProviderId = provider.Id,
                        ProviderName = provider.Name,
                        Model = n,
                        Active = isActive && string.Equals(n, (settings.ModelId ?? "").Trim(), StringComparison.Ordinal),
                    }).ToList(),
                });
            }

            // Активный провайдер всегда первым: чаще всего выбирают среди его моделей.
            return result.OrderByDescending(p => p.ActiveProvider).ToList();
        }

        /// <summary>
        /// Можно ли предложить введённый текст как имя своей модели: он непустой и не совпадает ни с одной из показанных моделей
        /// активного провайдера.
        /// </summary>
        public static bool IsCustomModel(IEnumerable<ProviderChoices> providers, string typed)
        {
            var text = (typed ?? "").Trim();
            if (text.Length == 0)
                return false;
            return !providers.Where(p => p.ActiveProvider).SelectMany(p => p.Models).Any(m => string.Equals(m.Model, text, StringComparison.Ordinal));
        }

        private static bool Contains(string source, string text) =>
            !string.IsNullOrEmpty(source) && source.IndexOf(text, StringComparison.CurrentCultureIgnoreCase) >= 0;
    }
}
