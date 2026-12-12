using System;
using System.Collections.Generic;
using System.Linq;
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
        public void Catalog_puts_the_active_provider_first_and_marks_the_chosen_model()
        {
            var catalog = ModelCatalog.Build(TwoProviders(), "");

            Assert.Equal(new[] { "b", "a" }, catalog.Select(p => p.ProviderId));
            Assert.Equal("custom-model", catalog[0].Models.Single().Model);
            Assert.True(catalog[0].Models.Single().Active);
            Assert.DoesNotContain(catalog[1].Models, m => m.Active);
            Assert.False(catalog[0].NoModels);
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
