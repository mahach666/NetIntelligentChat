using System;
using System.Collections.Generic;
using System.Linq;

namespace NetIntelligentChat.Core.Settings
{
    /// <summary>A model in the picker: provider, name and whether it is selected now.</summary>
    public sealed class ModelChoice
    {
        public string ProviderId { get; set; }
        public string ProviderName { get; set; }
        public string Model { get; set; }
        public bool Active { get; set; }
    }

    /// <summary>A provider in the model picker with a filtered list of its models.</summary>
    public sealed class ProviderChoices
    {
        public string ProviderId { get; set; }
        public string ProviderName { get; set; }
        public bool ActiveProvider { get; set; }

        /// <summary>The provider has no saved model list: the user is offered to refresh it.</summary>
        public bool NoModels { get; set; }

        public List<ModelChoice> Models { get; set; } = new List<ModelChoice>();
    }

    /// <summary>
    /// The list of providers and models for the picker with search. A provider's list is its saved models plus the last selected one
    /// (it may have been typed by hand). The active pair is "active provider - model from the settings".
    /// </summary>
    public static class ModelCatalog
    {
        // Markers of models that do not hold a conversation: embeddings, speech, images, video. At many providers they are in the same /models list.
        private static readonly string[] NotChatMarkers =
        {
            "embed", "embedding", "whisper", "tts", "dall-e", "image", "imagine", "video", "veo-", "seedance", "transcribe",
            "moderation", "rerank", "decision", "nano-banana", "bge-", "voyage-", "realtime", "-live-",
        };

        /// <summary>Keeps the models suitable for a conversation. If nothing is left after filtering, returns the list as is (a name can always be typed by hand).</summary>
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
                    ProviderName = string.IsNullOrWhiteSpace(provider.Name) ? "Provider" : provider.Name,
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

            // The active provider always comes first: most often the choice is among its models.
            return result.OrderByDescending(p => p.ActiveProvider).ToList();
        }

        /// <summary>
        /// Whether the typed text can be offered as the name of a custom model: it is not empty and matches none of the models shown
        /// of the active provider.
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
