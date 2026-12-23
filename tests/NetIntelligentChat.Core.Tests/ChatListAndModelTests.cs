using System;
using System.Collections.Generic;
using System.Linq;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.History;
using NetIntelligentChat.Core.Settings;
using Xunit;

namespace NetIntelligentChat.Core.Tests
{
    public class ChatListAndModelTests
    {
        private static ChatSummary Chat(string title, DateTime localTime, string model = null) =>
            new ChatSummary { Id = title, Title = title, UpdatedUtc = localTime.ToUniversalTime(), Model = model };

        [Fact]
        public void Chats_are_grouped_by_calendar_day_and_newest_first()
        {
            var now = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Local);
            var groups = ChatListGrouping.Group(new[]
            {
                Chat("old", now.AddDays(-20)),
                Chat("yesterday evening", now.AddDays(-1).Date.AddHours(23).AddMinutes(50)),
                Chat("morning", now.Date.AddHours(8)),
                Chat("midnight", now.Date.AddMinutes(1)),
                Chat("four days ago", now.AddDays(-4)),
            }, now);

            Assert.Equal(new[] { ChatListGrouping.Today, ChatListGrouping.Yesterday, ChatListGrouping.ThisWeek, ChatListGrouping.Earlier }, groups.Select(g => g.Title));
            Assert.Equal(new[] { "morning", "midnight" }, groups[0].Chats.Select(c => c.Title));
            Assert.Equal("yesterday evening", groups[1].Chats.Single().Title);
            Assert.Equal("four days ago", groups[2].Chats.Single().Title);
            Assert.Equal("old", groups[3].Chats.Single().Title);
        }

        [Fact]
        public void Empty_groups_are_skipped_and_an_empty_list_gives_no_groups()
        {
            var now = new DateTime(2026, 12, 10, 12, 0, 0, DateTimeKind.Local);
            var groups = ChatListGrouping.Group(new[] { Chat("only earlier", now.AddDays(-40)) }, now);

            Assert.Equal(ChatListGrouping.Earlier, groups.Single().Title);
            Assert.Empty(ChatListGrouping.Group(new ChatSummary[0], now));
        }

        [Fact]
        public void Filter_matches_title_or_model_ignoring_case()
        {
            var now = DateTime.Now;
            var chats = new[] { Chat("Find projects", now, "gpt-x"), Chat("Who am I", now, "Claude-Opus"), Chat("Other", now) };

            Assert.Equal(3, ChatListGrouping.Filter(chats, "  ").Count);
            Assert.Equal("Find projects", ChatListGrouping.Filter(chats, "PROJECTS").Single().Title);
            Assert.Equal("Who am I", ChatListGrouping.Filter(chats, "opus").Single().Title);
            Assert.Empty(ChatListGrouping.Filter(chats, "no such thing"));
        }

        private static ChatSettings TwoProviders()
        {
            var settings = new ChatSettings();
            settings.Providers.Add(new BuiltInAgentSettings { Id = "a", Name = "First", LastModel = "m-1", Models = new List<string> { "m-1", "m-2" } });
            settings.Providers.Add(new BuiltInAgentSettings { Id = "b", Name = "Second" });
            settings.ActiveProviderId = "b";
            settings.ModelId = "custom-model";
            return settings;
        }

        [Fact]
        public void Catalog_marks_the_chosen_model_and_keeps_the_order_of_the_providers_until_a_search()
        {
            var catalog = ModelCatalog.Build(TwoProviders(), "");

            Assert.Equal(new[] { "a", "b" }, catalog.Select(p => p.ProviderId));
            Assert.Equal("custom-model", catalog[1].Models.Single().Model);
            Assert.True(catalog[1].Models.Single().Active);
            Assert.DoesNotContain(catalog[0].Models, m => m.Active);
            Assert.False(catalog[1].NoModels);
            Assert.Equal(new[] { "b", "a" }, ModelCatalog.Build(TwoProviders(), "m").Select(p => p.ProviderId));
        }

        private static EngineOffer Claude() => new EngineOffer
        {
            Id = "claude-code",
            Name = "Claude",
            State = new EngineState
            {
                DefaultModelId = "default",
                Models = new[]
                {
                    new EngineModel { Id = "default", Name = "Recommended", Efforts = new[] { new EngineChoice { Id = "high" } } },
                    new EngineModel { Id = "sonnet", Name = "Sonnet", Description = "Everyday tasks", Efforts = new[] { new EngineChoice { Id = "high" } } },
                    new EngineModel { Id = "haiku", Name = "Haiku", Efforts = new EngineChoice[0] },
                },
            },
        };

        [Fact]
        public void Catalog_lists_the_programs_after_the_providers_with_what_is_known_about_their_models()
        {
            var catalog = ModelCatalog.Build(TwoProviders(), "", new[] { Claude(), new EngineOffer { Id = "gemini", Name = "Gemini CLI" } });

            Assert.Equal(new[] { "First", "Second", "Claude", "Gemini CLI" }, catalog.Select(p => p.ProviderName));
            Assert.Equal(new[] { "", "sonnet", "haiku" }, catalog[2].Models.Select(m => m.Model));
            Assert.Equal("Recommended", catalog[2].Models[0].Title);
            Assert.All(catalog.Skip(2), p => Assert.Null(p.ProviderId));
            Assert.Equal("", catalog[3].Models.Single().Model); // never started: only the engine's own choice
            Assert.NotEqual("", catalog[3].Models.Single().Title);
            Assert.Equal("custom-model", catalog.SelectMany(p => p.Models).Single(m => m.Active).Model);

            Assert.Equal("sonnet", ModelCatalog.Build(TwoProviders(), "SONN", new[] { Claude() }).Single().Models.Single().Model);
        }

        [Fact]
        public void With_a_program_selected_no_provider_is_the_active_one()
        {
            var settings = TwoProviders();
            settings.ChooseModel("claude-code", null, "sonnet");
            var catalog = ModelCatalog.Build(settings, "", new[] { Claude() });

            Assert.Equal("Claude", catalog.Single(p => p.ActiveProvider).ProviderName);
            Assert.Equal("sonnet", catalog.SelectMany(p => p.Models).Single(m => m.Active).Model);
            Assert.Equal("custom-model", catalog[1].Models.Single().Model); // the provider keeps its last model

            settings.ModelId = "typed-in-the-settings";
            Assert.Equal("typed-in-the-settings", ModelCatalog.Build(settings, "", new[] { Claude() }).SelectMany(p => p.Models).Single(m => m.Active).Title);
        }

        [Fact]
        public void An_empty_provider_is_not_offered_unless_it_is_in_use()
        {
            var settings = TwoProviders();
            settings.Providers.Add(new BuiltInAgentSettings { Id = "empty", Name = "New provider" });

            Assert.DoesNotContain(ModelCatalog.Build(settings, ""), p => p.ProviderId == "empty");
            settings.ActiveProviderId = "empty";
            settings.ModelId = "";
            Assert.Contains(ModelCatalog.Build(settings, ""), p => p.ProviderId == "empty");
        }

        [Fact]
        public void Choosing_a_model_keeps_what_was_chosen_for_the_others()
        {
            var settings = TwoProviders();
            settings.ChooseModel("claude-code", null, "sonnet");
            settings.EffortId = "high";
            settings.ChooseModel("gemini", null, "flash");
            Assert.Equal("", settings.EffortId ?? "");

            settings.ChooseModel(EngineIds.BuiltIn, "a", "m-2");
            Assert.Equal("a", settings.BuiltIn.Id);
            Assert.Equal("m-2", settings.ModelId);
            Assert.Equal("m-2", settings.Providers[0].LastModel);
            Assert.Equal("custom-model", settings.Providers[1].LastModel);
            Assert.Equal("flash", settings.EngineValues("gemini").ModelId);

            settings.ChooseModel("claude-code", null, "haiku");
            Assert.Equal("high", settings.EffortId);
            Assert.Equal("", Claude().State.EffortFor("haiku", settings.EffortId));
            Assert.Equal("high", Claude().State.EffortFor("sonnet", settings.EffortId));
        }

        [Fact]
        public void Catalog_reports_a_provider_without_models_and_filters_by_model_or_provider_name()
        {
            var settings = TwoProviders();
            settings.ModelId = "";

            var all = ModelCatalog.Build(settings, null);
            Assert.True(all.Single(p => p.ProviderId == "b").NoModels);

            var byModel = ModelCatalog.Build(settings, "M-2");
            Assert.Equal("a", byModel.Single().ProviderId);
            Assert.Equal("m-2", byModel.Single().Models.Single().Model);

            var byProvider = ModelCatalog.Build(settings, "first");
            Assert.Equal(2, byProvider.Single().Models.Count);
            Assert.Empty(ModelCatalog.Build(settings, "nothing"));
        }

        [Fact]
        public void Typed_text_that_is_not_in_the_list_is_offered_as_a_custom_model()
        {
            var settings = TwoProviders();
            settings.ActiveProviderId = "a";
            settings.ModelId = "m-1";
            var catalog = ModelCatalog.Build(settings, "m-");

            Assert.False(ModelCatalog.IsCustomModel(catalog, "m-2"));
            Assert.True(ModelCatalog.IsCustomModel(catalog, "my-own-model"));
            Assert.False(ModelCatalog.IsCustomModel(catalog, "   "));
            Assert.True(ModelCatalog.IsCustomModel(catalog, "m-2", "b")); // another provider's model
        }

        [Theory]
        [InlineData("dark", "dark")]
        [InlineData(" LIGHT ", "light")]
        [InlineData("auto", "auto")]
        [InlineData("pink", "auto")]
        [InlineData(null, "auto")]
        public void Theme_mode_is_normalised(string value, string expected) => Assert.Equal(expected, ThemeModes.Normalize(value));

        [Fact]
        public void Theme_survives_saving_and_unknown_values_fall_back_to_auto()
        {
            var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "pic-theme-" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                var store = new ChatSettingsStore(path, new PlainSecretProtector());
                var settings = new ChatSettings { Theme = ThemeModes.Dark };
                store.Save(settings);
                Assert.Equal(ThemeModes.Dark, store.Load().Theme);

                System.IO.File.WriteAllText(path, "{\"Theme\":\"neon\"}");
                Assert.Equal(ThemeModes.Auto, store.Load().Theme);
            }
            finally
            {
                if (System.IO.File.Exists(path))
                    System.IO.File.Delete(path);
            }
        }
    }
}
