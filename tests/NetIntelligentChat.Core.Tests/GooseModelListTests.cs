using System.Collections.Generic;
using System.Linq;
using NetIntelligentChat.Core.Acp;
using NetIntelligentChat.Core.Settings;
using Xunit;

namespace NetIntelligentChat.Core.Tests
{
    /// <summary>
    /// Seen on the live check of the model list: Goose names the models of its provider without the provider ("gpt-6.2-sol"), while the chat takes the model
    /// as "provider/model". A model chosen from the list went into the field as "gpt-6.2-sol" and the next start failed with "GOOSE_PROVIDER not found".
    /// </summary>
    public class GooseModelListTests
    {
        private static ChatSettings Settings(string model = "", params string[] variables)
        {
            var settings = new ChatSettings { EngineId = "goose", ModelId = model, Environment = new List<EnvVarSetting>() };
            for (var i = 0; i + 1 < variables.Length; i += 2)
                settings.Environment.Add(new EnvVarSetting { Name = variables[i], Value = variables[i + 1] });
            return settings;
        }

        [Fact]
        public void The_provider_is_the_typed_prefix_then_the_programs_variable_then_the_computers()
        {
            Assert.Equal("openai", GooseProfile.ProviderOf(Settings("openai/gpt-4o-mini", "GOOSE_PROVIDER", "anthropic"), n => "azure"));
            Assert.Equal("anthropic", GooseProfile.ProviderOf(Settings("gpt-4o-mini", "goose_provider", "anthropic"), n => "azure"));
            Assert.Equal("azure", GooseProfile.ProviderOf(Settings("", "OPENAI_API_KEY", "x"), n => n == "GOOSE_PROVIDER" ? "azure" : null));
            Assert.Equal("", GooseProfile.ProviderOf(Settings(), n => null));
            Assert.Equal("", GooseProfile.ProviderOf(Settings("/model-only"), n => null));   // a leading slash names no provider
            Assert.Equal("", GooseProfile.ProviderOf(Settings("", "GOOSE_PROVIDER", "  "), null));
        }

        [Fact]
        public void The_list_offers_provider_slash_model_so_a_chosen_entry_works_as_it_stands()
        {
            var models = GooseProfile.QualifyModels(new[]
            {
                new AcpModelChoice { Id = "gpt-6.2-sol", Name = "GPT 6.2 Sol" },
                new AcpModelChoice { Id = "gpt-4o-mini", Name = null },
                new AcpModelChoice { Id = "o3", Name = "o3" },
                new AcpModelChoice { Id = "  ", Name = "empty" },            // nothing to choose
                null,
            }, "openai");

            Assert.Equal(new[] { "openai/gpt-6.2-sol", "openai/gpt-4o-mini", "openai/o3" }, models.Select(m => m.Id));
            Assert.Equal("GPT 6.2 Sol", models[0].Name);
            Assert.Equal("gpt-4o-mini", models[1].Name);   // the name falls back to the bare identifier
        }

        [Fact]
        public void A_model_with_a_slash_keeps_it_after_the_provider_and_the_chat_splits_at_the_first_one()
        {
            // OpenRouter: provider "openrouter", model "anthropic/claude-sonnet"
            var chosen = GooseProfile.QualifyModels(new[] { new AcpModelChoice { Id = "anthropic/claude-sonnet" } }, "openrouter").Single().Id;
            Assert.Equal("openrouter/anthropic/claude-sonnet", chosen);
            Assert.Equal("openrouter", GooseProfile.ProviderOf(Settings(chosen), null));

            // a model of OpenRouter that is itself called openrouter/auto still gets the provider in front
            Assert.Equal("openrouter/openrouter/auto", GooseProfile.QualifyModels(new[] { new AcpModelChoice { Id = "openrouter/auto" } }, "openrouter").Single().Id);
        }

        [Fact]
        public void Without_a_provider_the_list_stays_as_the_program_gave_it()
        {
            var models = GooseProfile.QualifyModels(new[] { new AcpModelChoice { Id = "m1" } }, "");
            Assert.Equal("m1", models.Single().Id);
            Assert.Empty(GooseProfile.QualifyModels(null, "openai"));
        }
    }
}
