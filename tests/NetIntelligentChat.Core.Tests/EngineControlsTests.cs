using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NetIntelligentChat.Core.Acp;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.Settings;
using Xunit;

namespace NetIntelligentChat.Core.Tests
{
    /// <summary>What the chat remembers and shows about the model, the effort and the limits of an external engine.</summary>
    [Collection("Loc")]
    public class EngineControlsTests
    {
        private static readonly DateTime Now = new DateTime(2030, 1, 1, 12, 0, 0, DateTimeKind.Utc);

        [Theory]
        [InlineData(0.5, "Renews in 1 min")]
        [InlineData(59, "Renews in 59 min")]
        [InlineData(192, "Renews in 3 h 12 min")]
        [InlineData(1440, "Renews in 1 d 0 h")]
        [InlineData(5100, "Renews in 3 d 13 h")]
        [InlineData(0, "The limit has already been renewed.")]
        public void The_time_left_is_told_in_words(double minutes, string expected) =>
            Assert.Equal(expected, EngineLimitTexts.Reset(new EngineLimit { ResetsAt = Now.AddMinutes(minutes) }, Now));

        [Fact]
        public void The_limit_that_ends_first_is_shown_and_never_rounded_up()
        {
            var limits = new[] { new EngineLimit { Name = "A", UsedPercent = 12 }, new EngineLimit { Name = "B", UsedPercent = 99.9 } };
            Assert.Equal("B: 99%", EngineLimitTexts.Short(EngineLimitTexts.Tightest(limits)));
            Assert.Null(EngineLimitTexts.Tightest(null));
            Assert.Null(EngineLimitTexts.Tightest(new EngineLimit[0]));
            Assert.Equal("", EngineLimitTexts.Reset(limits[0], Now));
        }

        [Theory]
        [InlineData(79.9, EngineLimitLevel.Normal)]
        [InlineData(80, EngineLimitLevel.Warning)]
        [InlineData(90, EngineLimitLevel.Critical)]
        public void The_level_follows_the_percentage(double used, EngineLimitLevel expected) => Assert.Equal(expected, EngineLimit.LevelOf(used));

        [Fact]
        public void The_effort_is_kept_per_engine()
        {
            var settings = new ChatSettings { EngineId = "claude-code", ModelId = "opus", EffortId = "max" };
            settings.ActivateEngine("codex");
            Assert.Null(settings.EffortId);
            settings.EffortId = "low";
            settings.ActivateEngine("claude-code");
            Assert.Equal("max", settings.EffortId);
            Assert.Equal("low", settings.EngineValues("codex").EffortId);
            Assert.False(new EngineUserSettings { EffortId = "low" }.IsEmpty);
        }

        [Fact]
        public void Remembered_models_keep_their_efforts_and_old_files_are_read()
        {
            using (var dir = new TempDirectory())
            {
                var paths = ChatPaths.ForLocalAppData(dir.Path, "test");
                paths.EnsureCreated();
                EngineModelCache.Save(paths, "claude-code", new[]
                {
                    new AcpModelChoice { Id = "default", Name = "Default" },
                    new AcpModelChoice { Id = "opus", Name = "Opus", Description = "For complex work", Efforts = new[] { "low", "max" } },
                    new AcpModelChoice { Id = "haiku", Name = "Haiku", Efforts = new string[0] },
                });
                var known = EngineModelCache.Known(paths, "claude-code", claudeProgram: true);
                Assert.Equal("default", known.DefaultModelId);
                Assert.True(known.HasLimits);
                Assert.Null(known.Limits);
                Assert.Null(known.FindModel("").Efforts);
                Assert.Equal("For complex work", known.FindModel("opus").Description);
                Assert.Equal(new[] { "low", "max" }, known.EffortsOf("opus").Select(e => e.Id).ToArray());
                Assert.Empty(known.FindModel("haiku").Efforts);
                Assert.Empty(known.EffortsOf("typed-by-hand"));

                File.WriteAllText(Path.Combine(paths.Root, EngineModelCache.FileName), "{\"codex\":[{\"id\":\"gpt\",\"name\":\"GPT\"}]}");
                known = EngineModelCache.Known(paths, "codex", claudeProgram: false);
                Assert.Equal("GPT", known.Models.Single().Name);
                Assert.Null(known.DefaultModelId);
                Assert.False(known.HasLimits);
            }
        }
    }
}
