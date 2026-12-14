using System.IO;
using System.Linq;
using NetIntelligentChat.Core.Acp;
using NetIntelligentChat.Core.Settings;
using Xunit;

namespace NetIntelligentChat.Core.Tests
{
    /// <summary>The list of models an external program offered is kept between runs so the settings list is full without starting the program.</summary>
    public class EngineModelCacheTests
    {
        private static AcpModelChoice[] Models(params string[] ids) => ids.Select(id => new AcpModelChoice { Id = id, Name = id.ToUpperInvariant() }).ToArray();

        [Fact]
        public void Saved_models_come_back_for_the_same_program_only()
        {
            using (var dir = new TempDirectory())
            {
                var paths = new ChatPaths(dir.Path);
                EngineModelCache.Save(paths, "qwen", Models("coder", "plus"));
                EngineModelCache.Save(paths, "gemini", Models("pro"));

                var qwen = EngineModelCache.Load(paths, "qwen");
                Assert.Equal(new[] { "coder", "plus" }, qwen.Select(m => m.Id));
                Assert.Equal("CODER", qwen[0].Name);
                Assert.Equal(new[] { "pro" }, EngineModelCache.Load(paths, "gemini").Select(m => m.Id));
                Assert.Empty(EngineModelCache.Load(paths, "kimi"));
            }
        }

        [Fact]
        public void An_empty_answer_does_not_wipe_the_list_of_the_last_time()
        {
            using (var dir = new TempDirectory())
            {
                var paths = new ChatPaths(dir.Path);
                EngineModelCache.Save(paths, "qwen", Models("coder"));
                EngineModelCache.Save(paths, "qwen", new AcpModelChoice[0]); // signed out right now: it listed nothing
                Assert.Equal(new[] { "coder" }, EngineModelCache.Load(paths, "qwen").Select(m => m.Id));
            }
        }

        [Fact]
        public void A_missing_or_damaged_file_is_an_empty_list_and_saving_repairs_it()
        {
            using (var dir = new TempDirectory())
            {
                var paths = new ChatPaths(dir.Path);
                Assert.Empty(EngineModelCache.Load(paths, "qwen"));
                File.WriteAllText(Path.Combine(dir.Path, EngineModelCache.FileName), "{ not json");
                Assert.Empty(EngineModelCache.Load(paths, "qwen"));
                EngineModelCache.Save(paths, "qwen", Models("coder"));
                Assert.Single(EngineModelCache.Load(paths, "qwen"));
            }
        }

        [Fact]
        public void A_model_without_a_name_is_shown_by_its_identifier()
        {
            using (var dir = new TempDirectory())
            {
                var paths = new ChatPaths(dir.Path);
                EngineModelCache.Save(paths, "qwen", new[] { new AcpModelChoice { Id = "coder", Name = "" } });
                Assert.Equal("coder", EngineModelCache.Load(paths, "qwen").Single().Name);
            }
        }
    }
}
