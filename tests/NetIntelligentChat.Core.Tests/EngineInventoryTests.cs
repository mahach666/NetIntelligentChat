using System.Collections.Generic;
using System.IO;
using System.Linq;
using NetIntelligentChat.Core.Acp;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Settings;
using Xunit;

namespace NetIntelligentChat.Core.Tests
{
    public class EngineInventoryTests
    {
        private static void Put(string folder, string name)
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, name), "");
        }

        [Fact]
        public void Programs_are_found_in_PATH_and_in_the_usual_folders()
        {
            using (var dir = new TempDirectory())
            {
                var path = Path.Combine(dir.Path, "path");
                var usual = Path.Combine(dir.Path, "usual");
                Put(path, "gemini.cmd");
                Put(usual, "claude.cmd");
                Put(usual, "goose.exe");

                var found = EngineInventory.Look(CliCatalog.BuiltIn, new ChatSettings(), Path.Combine(dir.Path, "no-such") + Path.PathSeparator + "\"" + path + "\"", new[] { usual });

                Assert.Equal(new[] { "claude-code", "gemini", "goose" }, found.Where(p => p.Value == EnginePresence.Installed).Select(p => p.Key).OrderBy(k => k));
                Assert.Equal(CliCatalog.BuiltIn.Count + 2, found.Count); // every engine has an answer
                Assert.Equal(EnginePresence.Missing, found["claude"]); // the adapter is another program
            }
        }

        [Fact]
        public void A_program_without_its_adapter_is_told_apart()
        {
            using (var dir = new TempDirectory())
            {
                Put(dir.Path, "codex.exe");
                Assert.Equal(EnginePresence.NeedsAdapter, EngineInventory.Look(CliCatalog.BuiltIn, null, dir.Path, null)["codex"]);
                Put(dir.Path, "codex-acp.cmd");
                Assert.Equal(EnginePresence.Installed, EngineInventory.Look(CliCatalog.BuiltIn, null, dir.Path, null)["codex"]);
            }
        }

        [Fact]
        public void The_path_from_the_settings_counts_for_the_chosen_engine_and_for_the_remembered_ones()
        {
            using (var dir = new TempDirectory())
            {
                Put(dir.Path, "my-tool.exe");
                var tool = Path.Combine(dir.Path, "my-tool.exe");
                var settings = new ChatSettings
                {
                    EngineId = "kimi",
                    ExecutablePath = tool,
                    EngineSettings = new Dictionary<string, EngineUserSettings>
                    {
                        ["qwen"] = new EngineUserSettings { ExecutablePath = tool },
                        ["gemini"] = new EngineUserSettings { ExecutablePath = tool + ".gone" },
                    },
                };
                Put(dir.Path, "gemini.cmd");

                var found = EngineInventory.Look(CliCatalog.BuiltIn, settings, dir.Path, null);

                Assert.Equal(EnginePresence.Installed, found["kimi"]);
                Assert.Equal(EnginePresence.Installed, found["qwen"]);
                Assert.Equal(EnginePresence.Missing, found["gemini"]); // a wrong path is not silently replaced, the start would fail the same way
                Assert.Equal(EnginePresence.Missing, found["cline"]);
            }
        }

        [Fact]
        public void Nothing_to_look_in_finds_nothing() =>
            Assert.All(EngineInventory.Look(CliCatalog.BuiltIn, null, null, null).Values, presence => Assert.Equal(EnginePresence.Missing, presence));

        [Fact]
        public void A_refreshed_PATH_goes_to_the_program_and_the_users_own_wins()
        {
            using (var dir = new TempDirectory())
            {
                EngineBuildContext Context(string refreshed, params EnvVarSetting[] variables) => new EngineBuildContext
                {
                    Settings = new ChatSettings { EngineId = "gemini", Environment = variables.ToList() },
                    Paths = new ChatPaths(dir.Path),
                    Locate = (id, path) => "C:\\tools\\gemini.cmd",
                    RefreshedPath = refreshed,
                };

                Assert.False(EngineProfiles.Build(Context(null)).Environment.ContainsKey("PATH"));
                Assert.Equal("a;b", EngineProfiles.Build(Context("a;b")).Environment["PATH"]);
                Assert.Equal("mine", EngineProfiles.Build(Context("a;b", new EnvVarSetting { Name = "PATH", Value = "mine" })).Environment["PATH"]);
            }
        }

        [Fact]
        public void Tools_ask_for_room_for_long_results() =>
            Assert.Equal(500000, (int)new McpToolDefinition("t", "d", null, true).ToJson()["_meta"]["anthropic/maxResultSizeChars"]);
    }
}
