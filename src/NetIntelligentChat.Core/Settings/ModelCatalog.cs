using System;
using System.Collections.Generic;
using System.Linq;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.Localization;

namespace NetIntelligentChat.Core.Settings
{
    /// <summary>A model in the picker: provider or external engine, name and whether it is selected now.</summary>
    public sealed class ModelChoice
    {
        /// <summary><see cref="EngineIds.BuiltIn"/>: a model of a provider of the built-in agent.</summary>
        public string EngineId { get; set; } = EngineIds.BuiltIn;

        /// <summary>null for an external engine.</summary>
        public string ProviderId { get; set; }
        public string ProviderName { get; set; }

        /// <summary>Empty: the external engine decides itself.</summary>
        public string Model { get; set; }

        /// <summary>The name on the screen.</summary>
        public string Title { get; set; }

        public string Description { get; set; }
        public bool Active { get; set; }
    }

    /// <summary>An external engine for the picker and what is known about its models.</summary>
    public sealed class EngineOffer
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public EngineState State { get; set; } = EngineState.Empty;
    }

    /// <summary>A provider or an external engine in the model picker with a filtered list of its models.</summary>
    public sealed class ProviderChoices
    {
        /// <summary><see cref="EngineIds.BuiltIn"/>: a provider of the built-in agent.</summary>
        public string EngineId { get; set; } = EngineIds.BuiltIn;

        /// <summary>null for an external engine.</summary>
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

        public static List<ProviderChoices> Build(ChatSettings settings, string filter) => Build(settings, filter, null);

        /// <summary>The providers in the order of the settings, then the external engines. While searching, the selected one comes first.</summary>
        public static List<ProviderChoices> Build(ChatSettings settings, string filter, IEnumerable<EngineOffer> engines)
        {
            var text = (filter ?? "").Trim();
            var result = new List<ProviderChoices>();
            var activeId = settings.EngineId == EngineIds.BuiltIn ? settings.BuiltIn.Id : null; // else ModelId belongs to the external engine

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

                if (!isActive && names.Count == 0 && string.IsNullOrWhiteSpace(provider.BaseUrl))
                    continue; // the empty provider every settings file has: nothing can be chosen there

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
                        Title = n,
                        Active = isActive && string.Equals(n, (settings.ModelId ?? "").Trim(), StringComparison.Ordinal),
                    }).ToList(),
                });
            }

            foreach (var engine in engines ?? Enumerable.Empty<EngineOffer>())
            {
                var choices = Engine(settings, engine);
                if (text.Length > 0 && !Contains(choices.ProviderName, text))
                    choices.Models.RemoveAll(m => !Contains(m.Title, text) && !Contains(m.Model, text));
                if (choices.Models.Count > 0)
                    result.Add(choices);
            }

            // Without a search the order must not change with the choice: the list is open while the user chooses.
            return text.Length == 0 ? result : result.OrderByDescending(p => p.ActiveProvider).ToList();
        }

        private static ProviderChoices Engine(ChatSettings settings, EngineOffer engine)
        {
            var active = settings.EngineId == engine.Id;
            var state = engine.State ?? EngineState.Empty;
            var chosen = ((active ? settings.ModelId : settings.EngineValues(engine.Id).ModelId) ?? "").Trim();
            if (chosen == state.DefaultModelId)
                chosen = "";
            var result = new ProviderChoices { EngineId = engine.Id, ProviderName = engine.Name, ActiveProvider = active };
            void Add(string id, string title, string description) => result.Models.Add(new ModelChoice
            {
                EngineId = engine.Id, ProviderName = engine.Name, Model = id, Title = title, Description = description, Active = active && id == chosen,
            });

            if (state.DefaultModelId == null)
                Add("", Loc.T("Default"), Loc.T("The model set in the engine itself."));
            foreach (var model in state.Models)
                Add(model.Id == state.DefaultModelId ? "" : model.Id, string.IsNullOrWhiteSpace(model.Name) ? model.Id : model.Name, model.Description);
            if (result.Models.All(m => m.Model != chosen))
                Add(chosen, chosen.Length == 0 ? Loc.T("Default") : chosen, null); // typed in the settings, or the engine does not offer it any more
            return result;
        }

        /// <summary>
        /// Whether the typed text can be offered as the name of a custom model: it is not empty and matches none of the models shown
        /// of the provider (null: of the active one).
        /// </summary>
        public static bool IsCustomModel(IEnumerable<ProviderChoices> providers, string typed, string providerId = null)
        {
            var text = (typed ?? "").Trim();
            if (text.Length == 0)
                return false;
            return !providers.Where(p => providerId == null ? p.ActiveProvider : p.ProviderId == providerId).SelectMany(p => p.Models)
                .Any(m => string.Equals(m.Model, text, StringComparison.Ordinal));
        }

        private static bool Contains(string source, string text) =>
            !string.IsNullOrEmpty(source) && source.IndexOf(text, StringComparison.CurrentCultureIgnoreCase) >= 0;
    }
}
