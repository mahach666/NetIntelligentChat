using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Accounts;
using NetIntelligentChat.Core.Acp;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Rpc;
using NetIntelligentChat.Core.Settings;
using Xunit;

namespace NetIntelligentChat.Core.Tests
{
    /// <summary>The list of agent CLIs: built-in entries and the user's engines.json.</summary>
    [Collection("Loc")]
    public class CliCatalogTests
    {
        private static IReadOnlyList<CliEngine> LoadJson(string json, out IReadOnlyList<string> problems)
        {
            using (var dir = new TempDirectory())
            {
                var file = Path.Combine(dir.Path, CliCatalog.UserFileName);
                File.WriteAllText(file, json);
                return CliCatalog.Load(file, out problems);
            }
        }

        [Fact]
        public void Built_in_entries_are_well_formed()
        {
            var ids = CliCatalog.BuiltIn.Select(e => e.Id).ToList();
            Assert.Equal(ids.Count, ids.Distinct().Count());
            Assert.DoesNotContain(EngineIds.BuiltIn, ids);
            Assert.DoesNotContain(EngineIds.OpenCode, ids);
            Assert.DoesNotContain(EngineIds.Goose, ids);
            Assert.DoesNotContain(EngineIds.Custom, ids);
            foreach (var engine in CliCatalog.BuiltIn)
            {
                Assert.False(string.IsNullOrWhiteSpace(engine.Name));
                Assert.NotEmpty(engine.Executables);
                Assert.All(engine.Executables, name => Assert.Equal(name, Path.GetFileName(name)));
                Assert.False(string.IsNullOrWhiteSpace(engine.InstallHint));
                Assert.False(string.IsNullOrWhiteSpace(engine.SignInHint));
            }
        }

        [Theory]
        [InlineData("gemini", "--acp")]
        [InlineData("copilot", "--acp")]
        [InlineData("kimi", "acp")]
        [InlineData("cursor", "acp")]
        public void Well_known_launch_lines_match_the_acp_registry(string id, string argument)
        {
            Assert.Equal(new[] { argument }, CliCatalog.Find(CliCatalog.BuiltIn, id).Arguments);
        }

        [Fact]
        public void Qwen_starts_in_its_ask_mode_because_its_own_default_approves_actions_without_the_chat_cards()
        {
            // Qwen Code defaults to "auto" (its model approves what it judges safe): the chat's confirmation cards would be skipped.
            Assert.Equal(new[] { "--acp", "--approval-mode", "default" }, CliCatalog.Find(CliCatalog.BuiltIn, "qwen").Arguments);
        }

        [Fact]
        public void Adapters_for_claude_and_codex_run_without_arguments_through_npx_packages()
        {
            Assert.Empty(CliCatalog.Find(CliCatalog.BuiltIn, "claude").Arguments);
            Assert.Equal("@agentclientprotocol/claude-agent-acp", CliCatalog.Find(CliCatalog.BuiltIn, "claude").NpxPackage);
            Assert.Equal("@agentclientprotocol/codex-acp", CliCatalog.Find(CliCatalog.BuiltIn, "codex").NpxPackage);
        }

        [Fact]
        public void Claude_entry_warns_about_subscription_sign_in_and_points_to_an_api_key()
        {
            var claude = CliCatalog.Find(CliCatalog.BuiltIn, "claude");

            Assert.Contains("ANTHROPIC_API_KEY", claude.ApiKeyVariables);
            Assert.Contains("subscription", claude.Terms);
        }

        [Fact]
        public void Starter_file_is_valid_and_adds_no_engine()
        {
            var list = LoadJson(CliCatalog.StarterFile, out var problems);

            Assert.Empty(problems);
            Assert.Equal(CliCatalog.BuiltIn.Count, list.Count);
        }

        [Fact]
        public void Starter_file_is_created_once_and_never_overwritten()
        {
            using (var dir = new TempDirectory())
            {
                var paths = new ChatPaths(Path.Combine(dir.Path, "root"));

                var file = CliCatalog.EnsureUserFile(paths);
                Assert.Equal(Path.Combine(paths.Root, CliCatalog.UserFileName), file);
                Assert.Equal(CliCatalog.StarterFile.Replace("\r\n", "\n"), File.ReadAllText(file));

                File.WriteAllText(file, "{ \"engines\": [] } // mine");
                CliCatalog.EnsureUserFile(paths);
                Assert.EndsWith("// mine", File.ReadAllText(file));
            }
        }

        [Fact]
        public void Reload_keeps_the_problems_of_the_file_for_the_settings_window()
        {
            using (var dir = new TempDirectory())
            {
                var paths = new ChatPaths(Path.Combine(dir.Path, "root"));
                Directory.CreateDirectory(paths.Root);
                File.WriteAllText(Path.Combine(paths.Root, CliCatalog.UserFileName),
                    @"{ ""engines"": [ { ""id"": ""ok"", ""executables"": [""ok.exe""] }, { ""id"": ""Bad Id"", ""executables"": [""x.exe""] } ] }");
                try
                {
                    var problems = CliCatalog.Reload(paths);

                    Assert.Single(problems);
                    Assert.Equal(problems, CliCatalog.Problems);
                    Assert.NotNull(CliCatalog.Find(CliCatalog.Current, "ok"));
                    Assert.Equal("ok", CliCatalog.CurrentName("ok"));
                }
                finally
                {
                    CliCatalog.Reload(null);
                }
                Assert.Empty(CliCatalog.Problems);
                Assert.Null(CliCatalog.Find(CliCatalog.Current, "ok"));
            }
        }

        [Fact]
        public void Missing_user_file_gives_only_the_built_in_list()
        {
            var list = CliCatalog.Load(Path.Combine(Path.GetTempPath(), "no-such-" + Guid.NewGuid().ToString("N") + ".json"), out var problems);

            Assert.Equal(CliCatalog.BuiltIn.Count, list.Count);
            Assert.Empty(problems);
        }

        [Fact]
        public void User_entries_are_added_and_can_replace_a_built_in_one()
        {
            var list = LoadJson(@"{ ""engines"": [
                { ""id"": ""mine"", ""name"": ""My agent"", ""executables"": [""mine.exe""], ""arguments"": [""acp""], ""env"": { ""A"": ""1"" } },
                { ""id"": ""gemini"", ""name"": ""Gemini (custom)"", ""executables"": [""g.exe""], ""npx"": ""@google/gemini-cli@0.73.0"" } ] }", out var problems);

            Assert.Empty(problems);
            var mine = CliCatalog.Find(list, "mine");
            Assert.True(mine.FromUser);
            Assert.Equal(new[] { "acp" }, mine.Arguments);
            Assert.Equal("1", mine.Environment["A"]);
            Assert.Equal("Gemini (custom)", CliCatalog.Find(list, "gemini").Name);
            Assert.Equal(CliCatalog.BuiltIn.Count + 1, list.Count);
            Assert.Equal("gemini", list.First(e => e.Name == "Gemini (custom)").Id);
        }

        [Theory]
        [InlineData(@"{ ""engines"": [ { ""id"": ""Bad Id"", ""executables"": [""a.exe""] } ] }", "invalid id")]
        [InlineData(@"{ ""engines"": [ { ""id"": ""opencode"", ""executables"": [""a.exe""] } ] }", "reserved")]
        [InlineData(@"{ ""engines"": [ { ""id"": ""builtin"", ""executables"": [""a.exe""] } ] }", "reserved")]
        [InlineData(@"{ ""engines"": [ { ""id"": ""x"" } ] }", "executables")]
        [InlineData(@"{ ""engines"": [ { ""id"": ""x"", ""executables"": [""..\\evil.exe""] } ] }", "plain file name")]
        [InlineData(@"{ ""engines"": [ { ""id"": ""x"", ""executables"": [""C:\\tools\\a.exe""] } ] }", "plain file name")]
        [InlineData(@"{ ""engines"": [ { ""id"": ""x"", ""npx"": ""not a package; rm"" } ] }", "npm package")]
        [InlineData(@"{ ""engines"": [ ""text"" ] }", "not an object")]
        [InlineData(@"{ ""other"": [] }", "engines")]
        [InlineData(@"{ not json", "engines.json")]
        public void Invalid_user_entries_are_reported_and_skipped(string json, string expected)
        {
            var list = LoadJson(json, out var problems);

            Assert.Equal(CliCatalog.BuiltIn.Count, list.Count);
            Assert.Contains(problems, p => p.Contains(expected));
        }

        [Fact]
        public void One_bad_entry_does_not_hide_the_good_ones()
        {
            var list = LoadJson(@"{ ""engines"": [ { ""id"": ""BAD"" }, { ""id"": ""ok"", ""executables"": [""ok.exe""] } ] }", out var problems);

            Assert.Single(problems);
            Assert.NotNull(CliCatalog.Find(list, "ok"));
        }

        [Fact]
        public void Name_resolver_gives_display_names_for_catalog_ids_only()
        {
            Assert.Equal("Gemini CLI", CliCatalog.NameOf("gemini"));
            Assert.Null(CliCatalog.NameOf("nope"));
            Assert.Null(CliCatalog.NameOf(null));
        }
    }

    /// <summary>Where a catalog CLI is found and how it is started.</summary>
    [Collection("Loc")]
    public class CliLauncherTests
    {
        private static CliEngine Gemini => CliCatalog.Find(CliCatalog.BuiltIn, "gemini");

        [Fact]
        public void Installed_program_is_found_on_path_and_gets_the_acp_arguments()
        {
            using (var bin = new TempDirectory())
            {
                var exe = Path.Combine(bin.Path, "gemini.cmd");
                File.WriteAllText(exe, "");

                var result = CliLauncher.Resolve(Gemini, new ChatSettings(), bin.Path, null);

                Assert.Equal(CliAvailability.Installed, result.Availability);
                Assert.Equal(exe, result.FileName);
                Assert.Equal(new[] { "--acp" }, result.Arguments);
                Assert.Contains(exe, result.Message);
            }
        }

        [Fact]
        public void Windows_shim_is_preferred_over_the_bare_name()
        {
            using (var bin = new TempDirectory())
            {
                File.WriteAllText(Path.Combine(bin.Path, "gemini"), "");
                File.WriteAllText(Path.Combine(bin.Path, "gemini.cmd"), "");

                Assert.Equal(Path.Combine(bin.Path, "gemini.cmd"), CliLauncher.Resolve(Gemini, new ChatSettings(), bin.Path, null).FileName);
            }
        }

        [Fact]
        public void Explicit_path_that_does_not_exist_is_reported_and_never_replaced_by_a_search()
        {
            using (var bin = new TempDirectory())
            {
                File.WriteAllText(Path.Combine(bin.Path, "gemini.cmd"), "");
                var settings = new ChatSettings { ExecutablePath = Path.Combine(bin.Path, "gone.exe"), AllowPackageRunners = true };

                var result = CliLauncher.Resolve(Gemini, settings, bin.Path, null);

                Assert.Equal(CliAvailability.Missing, result.Availability);
                Assert.Contains("gone.exe", result.Message);
            }
        }

        [Fact]
        public void Missing_program_says_how_to_install_it_and_offers_the_package_runner_setting()
        {
            var result = CliLauncher.Resolve(Gemini, new ChatSettings(), "", null);

            Assert.Equal(CliAvailability.Missing, result.Availability);
            Assert.Null(result.FileName);
            Assert.Contains("npm install -g @google/gemini-cli", result.Message);
            Assert.Contains("allow package runners", result.Message);
            Assert.Contains("gemini-cli. Or allow", result.Message); // the hint is a phrase: it is closed before the next sentence
            Assert.DoesNotContain("npm install", result.Summary); // the settings page shows the hint in its guide
            Assert.Contains("allow package runners", result.Summary);
        }

        [Fact]
        public void Package_runner_starts_npx_only_when_allowed_and_installed()
        {
            using (var bin = new TempDirectory())
            {
                var npx = Path.Combine(bin.Path, "npx.cmd");
                File.WriteAllText(npx, "");

                var denied = CliLauncher.Resolve(Gemini, new ChatSettings(), bin.Path, null);
                var allowed = CliLauncher.Resolve(Gemini, new ChatSettings { AllowPackageRunners = true }, bin.Path, null);

                Assert.Equal(CliAvailability.Missing, denied.Availability);
                Assert.Equal(CliAvailability.PackageRunner, allowed.Availability);
                Assert.Equal(npx, allowed.FileName);
                Assert.Equal(new[] { "-y", "@google/gemini-cli", "--acp" }, allowed.Arguments);
            }
        }

        [Fact]
        public void Package_runner_without_node_is_missing_with_a_clear_reason()
        {
            var result = CliLauncher.Resolve(Gemini, new ChatSettings { AllowPackageRunners = true }, "", null);

            Assert.Equal(CliAvailability.Missing, result.Availability);
            Assert.Contains("npx", result.Message);
        }

        [Fact]
        public void Engines_without_a_package_never_use_npx()
        {
            using (var bin = new TempDirectory())
            {
                File.WriteAllText(Path.Combine(bin.Path, "npx.cmd"), "");
                var cursor = CliCatalog.Find(CliCatalog.BuiltIn, "cursor");

                var result = CliLauncher.Resolve(cursor, new ChatSettings { AllowPackageRunners = true }, bin.Path, null);

                Assert.Equal(CliAvailability.Missing, result.Availability);
                Assert.Contains("cursor.com/cli", result.Message);
            }
        }
    }

    /// <summary>Launch profile of catalog CLIs through <see cref="EngineProfiles"/>.</summary>
    [Collection("Loc")]
    public class CliProfileTests
    {
        private static EngineBuildContext Context(TempDirectory dir, ChatSettings settings, Func<string, string, string> locate = null) => new EngineBuildContext
        {
            Settings = settings,
            Paths = new ChatPaths(Path.Combine(dir.Path, "root")),
            Profile = TestProfiles.Pilotlike(),
            BridgePath = "C:\\mod\\nic-bridge.exe",
            HostEnvironment = new Dictionary<string, string> { ["PILOT_PASSWORD"] = "x", ["PATH"] = "p" },
            Locate = locate ?? ((id, explicitPath) => explicitPath ?? "C:\\tools\\" + id + ".exe"),
        };

        [Fact]
        public void Catalog_engine_is_started_with_its_acp_arguments_plus_the_users()
        {
            using (var dir = new TempDirectory())
            {
                var launch = EngineProfiles.Build(Context(dir, new ChatSettings { EngineId = "gemini", ExtraArguments = "--model gemini-3-pro" }));

                Assert.Equal("Gemini CLI", launch.DisplayName);
                Assert.Equal("C:\\tools\\gemini.exe", launch.FileName);
                Assert.Equal(new[] { "--acp", "--model", "gemini-3-pro" }, launch.Arguments);
            }
        }

        [Fact]
        public void Codex_bridge_has_a_separate_name_from_the_external_mcp_server()
        {
            Assert.Equal("nic_pilot", EngineProfiles.BridgeServerName("codex", "pilot"));
            Assert.Equal("nic_revit", EngineProfiles.BridgeServerName("codex", "revit"));
            Assert.Equal("pilot", EngineProfiles.BridgeServerName(EngineIds.OpenCode, "pilot"));
            Assert.Equal("pilot", EngineProfiles.BridgeServerName(EngineIds.Goose, "pilot"));
            Assert.Equal("pilot", EngineProfiles.BridgeServerName(EngineIds.Custom, "pilot"));
        }

        [Fact]
        public void Catalog_engine_is_unrestricted_so_every_permission_goes_to_the_user()
        {
            using (var dir = new TempDirectory())
            {
                var launch = EngineProfiles.Build(Context(dir, new ChatSettings { EngineId = "codex" }));

                Assert.False(launch.RestrictedByUs);
                Assert.False(launch.SystemPromptDelivered);
                Assert.False(launch.ModelAppliedByConfig);
            }
        }

        [Fact]
        public void Host_secrets_are_removed_and_the_clis_own_profile_is_not_redirected()
        {
            using (var dir = new TempDirectory())
            {
                var launch = EngineProfiles.Build(Context(dir, new ChatSettings { EngineId = "copilot" }));

                Assert.Null(launch.Environment["PILOT_PASSWORD"]);
                Assert.False(launch.Environment.ContainsKey("HOME"));
                Assert.False(launch.Environment.ContainsKey("USERPROFILE"));
            }
        }

        [Fact]
        public void Catalog_environment_applies_and_the_users_environment_wins()
        {
            using (var dir = new TempDirectory())
            {
                var settings = new ChatSettings
                {
                    EngineId = "auggie",
                    Environment = new List<EnvVarSetting>
                    {
                        new EnvVarSetting { Name = "AUGMENT_DISABLE_AUTO_UPDATE", Value = "0" },
                        new EnvVarSetting { Name = "AUGMENT_API_TOKEN", Value = "secret-token", Secret = true },
                    },
                };

                var launch = EngineProfiles.Build(Context(dir, settings));

                Assert.Equal("0", launch.Environment["AUGMENT_DISABLE_AUTO_UPDATE"]);
                Assert.Equal("secret-token", launch.Environment["AUGMENT_API_TOKEN"]);
                Assert.Contains("secret-token", launch.SecretValues);
            }
        }

        [Fact]
        public void Catalog_environment_is_used_when_the_user_sets_nothing()
        {
            using (var dir = new TempDirectory())
            {
                var launch = EngineProfiles.Build(Context(dir, new ChatSettings { EngineId = "auggie" }));

                Assert.Equal("1", launch.Environment["AUGMENT_DISABLE_AUTO_UPDATE"]);
            }
        }

        [Fact]
        public void Missing_catalog_engine_throws_the_instructions()
        {
            using (var dir = new TempDirectory())
            {
                var context = Context(dir, new ChatSettings { EngineId = "qwen" }, (id, p) => null);

                var ex = Assert.Throws<EngineConfigurationException>(() => EngineProfiles.Build(context));

                Assert.Contains("Qwen Code was not found", ex.Message);
                Assert.Contains("npm install -g @qwen-code/qwen-code", ex.Message);
            }
        }

        [Fact]
        public void Entries_from_the_users_catalog_are_launched_like_built_in_ones()
        {
            using (var dir = new TempDirectory())
            {
                var context = Context(dir, new ChatSettings { EngineId = "mine" });
                context.Catalog = new[] { new CliEngine { Id = "mine", Name = "My agent", Executables = new[] { "mine.exe" }, Arguments = new[] { "serve", "--acp" } } };

                var launch = EngineProfiles.Build(context);

                Assert.Equal("My agent", launch.DisplayName);
                Assert.Equal(new[] { "serve", "--acp" }, launch.Arguments);
            }
        }

        [Fact]
        public void Unknown_engine_ids_are_still_an_error()
        {
            using (var dir = new TempDirectory())
            {
                Assert.Throws<EngineConfigurationException>(() => EngineProfiles.Build(Context(dir, new ChatSettings { EngineId = "no-such-engine" })));
            }
        }

        [Fact]
        public void Opencode_goose_and_custom_keep_their_own_profiles()
        {
            using (var dir = new TempDirectory())
            {
                Assert.Equal("OpenCode", EngineProfiles.Build(Context(dir, new ChatSettings { EngineId = EngineIds.OpenCode })).DisplayName);
                Assert.Equal("Goose", EngineProfiles.Build(Context(dir, new ChatSettings { EngineId = EngineIds.Goose })).DisplayName);
            }
        }
    }

    /// <summary>Per-engine settings: switching engines must not mix up paths, arguments, models and keys.</summary>
    [Collection("Loc")]
    public class EngineSettingsTests
    {
        private sealed class MarkingProtector : ISecretProtector
        {
            public string Protect(string plain) => new string(plain.Reverse().ToArray());

            public string Unprotect(string protectedValue) => new string(protectedValue.Reverse().ToArray());
        }

        [Fact]
        public void Switching_engines_keeps_each_engines_own_values()
        {
            var settings = new ChatSettings { EngineId = "gemini", ExecutablePath = "C:\\g.cmd", ModelId = "g-model", ExtraArguments = "--x" };

            settings.ActivateEngine("codex");
            Assert.Equal("codex", settings.EngineId);
            Assert.Null(settings.ExecutablePath);
            Assert.Null(settings.ModelId);
            settings.ModelId = "c-model";

            settings.ActivateEngine("gemini");
            Assert.Equal("C:\\g.cmd", settings.ExecutablePath);
            Assert.Equal("g-model", settings.ModelId);
            Assert.Equal("--x", settings.ExtraArguments);

            settings.ActivateEngine("codex");
            Assert.Equal("c-model", settings.ModelId);
        }

        [Fact]
        public void Environment_lists_are_copied_not_shared_between_engines()
        {
            var settings = new ChatSettings { EngineId = "gemini", Environment = new List<EnvVarSetting> { new EnvVarSetting { Name = "A", Value = "1" } } };

            settings.ActivateEngine("codex");
            settings.Environment.Add(new EnvVarSetting { Name = "B", Value = "2" });
            settings.ActivateEngine("gemini");

            Assert.Equal(new[] { "A" }, settings.Environment.Select(e => e.Name));
        }

        [Fact]
        public void Built_in_agent_does_not_store_engine_fields()
        {
            var settings = new ChatSettings { EngineId = EngineIds.BuiltIn, ModelId = "m" };

            settings.RememberEngine();
            settings.ActivateEngine(EngineIds.BuiltIn);

            Assert.Empty(settings.EngineSettings);
        }

        [Fact]
        public void Per_engine_secrets_are_protected_on_disk_and_restored_on_load()
        {
            using (var dir = new TempDirectory())
            {
                var path = Path.Combine(dir.Path, "settings.json");
                var store = new ChatSettingsStore(path, new MarkingProtector());
                var settings = new ChatSettings { EngineId = "gemini", AllowPackageRunners = true };
                settings.Environment.Add(new EnvVarSetting { Name = "GEMINI_API_KEY", Value = "AIza-secret", Secret = true });
                settings.RememberEngine();

                store.Save(settings);
                var onDisk = File.ReadAllText(path);
                var loaded = store.Load();

                Assert.DoesNotContain("AIza-secret", onDisk);
                Assert.True(loaded.AllowPackageRunners);
                Assert.Equal("AIza-secret", loaded.EngineValues("gemini").Environment.Single().Value);
                Assert.Equal("AIza-secret", loaded.Environment.Single().Value);
            }
        }

        [Fact]
        public void A_file_from_before_per_engine_settings_keeps_the_selected_engines_fields()
        {
            using (var dir = new TempDirectory())
            {
                var path = Path.Combine(dir.Path, "settings.json");
                File.WriteAllText(path, new JObject { ["EngineId"] = "opencode", ["ExecutablePath"] = "C:\\oc.exe", ["ModelId"] = "m" }.ToString());

                var loaded = new ChatSettingsStore(path, new PlainSecretProtector()).Load();

                Assert.Equal("C:\\oc.exe", loaded.EngineValues("opencode").ExecutablePath);
                Assert.Equal("m", loaded.EngineValues("opencode").ModelId);
                Assert.Equal("C:\\oc.exe", loaded.ExecutablePath);
            }
        }

        [Fact]
        public void Package_runners_are_off_by_default()
        {
            Assert.False(new ChatSettings().AllowPackageRunners);
        }

        [Fact]
        public void Engine_display_name_comes_from_the_resolver_for_unknown_ids()
        {
            var previous = EngineIds.NameResolver;
            try
            {
                EngineIds.NameResolver = CliCatalog.NameOf;

                Assert.Equal("Gemini CLI", EngineIds.DisplayName("gemini"));
                Assert.Equal("OpenCode", EngineIds.DisplayName(EngineIds.OpenCode));
            }
            finally
            {
                EngineIds.NameResolver = previous;
            }
        }
    }

    /// <summary>ACP sign-in: parsing the methods, recognising "auth required", running the flows against the fake engine.</summary>
    [Collection("Loc")]
    public class AcpSignInTests
    {
        private static string FakeEngineDll => Path.Combine(AppContext.BaseDirectory, "fake-engine", "NetIntelligentChat.FakeEngine.dll");

        private static EngineLaunch Launch(params string[] arguments) => new EngineLaunch
        {
            DisplayName = "Fake",
            FileName = "dotnet",
            Arguments = new[] { FakeEngineDll }.Concat(arguments).ToArray(),
            WorkingDirectory = Path.GetTempPath(),
        };

        [Fact]
        public void Auth_methods_are_parsed_with_type_arguments_and_environment()
        {
            var methods = AcpClient.ParseAuthMethods(JArray.Parse(@"[
                { ""id"": ""a"", ""name"": ""Agent login"" },
                { ""id"": ""t"", ""type"": ""terminal"", ""args"": [""--login""], ""env"": { ""X"": ""1"" } },
                { ""name"": ""no id"" } ]"));

            Assert.Equal(2, methods.Length);
            Assert.True(methods[0].IsAgent);
            Assert.True(methods[1].IsTerminal);
            Assert.Equal(new[] { "--login" }, methods[1].Args);
            Assert.Equal("1", methods[1].Env["X"]);
        }

        [Theory]
        [InlineData(-32000, "anything", true)]
        [InlineData(-32603, "auth_required", true)]
        [InlineData(-32603, "Authentication required: run login", true)]
        [InlineData(-32603, "You are not authenticated", true)]
        [InlineData(-32603, "internal error", false)]
        [InlineData(-32601, "Method not found", false)]
        public void Auth_required_is_recognised_by_code_and_wording(int code, string message, bool expected)
        {
            Assert.Equal(expected, AcpClient.IsAuthRequired(new JsonRpcException(code, message)));
        }

        [Fact]
        public async Task Probe_of_an_engine_without_sign_in_is_ready_and_lists_models()
        {
            var result = await EngineProbe.RunAsync(Launch(), Path.GetTempPath(), TimeSpan.FromSeconds(30), CancellationToken.None);

            Assert.Equal(EngineProbeStatus.Ready, result.Status);
            Assert.Equal("fake-engine", result.AgentName);
            Assert.Equal(new[] { "m1", "m2" }, result.Models.Select(m => m.Id));
            Assert.Equal("m1", result.CurrentModelId);
            Assert.Contains("Models offered: 2", result.Message);
        }

        [Fact]
        public async Task Probe_reports_sign_in_required_and_the_methods()
        {
            var result = await EngineProbe.RunAsync(Launch("--auth", "agent"), Path.GetTempPath(), TimeSpan.FromSeconds(30), CancellationToken.None);

            Assert.Equal(EngineProbeStatus.SignInRequired, result.Status);
            Assert.Equal("login", result.AuthMethods.Single().Id);
            Assert.True(result.AuthMethods.Single().IsAgent);
        }

        [Fact]
        public async Task Probe_of_a_program_that_cannot_start_fails_with_the_reason()
        {
            var launch = new EngineLaunch { DisplayName = "Nothing", FileName = "no-such-program-" + Guid.NewGuid().ToString("N"), WorkingDirectory = Path.GetTempPath() };

            var result = await EngineProbe.RunAsync(launch, Path.GetTempPath(), TimeSpan.FromSeconds(30), CancellationToken.None);

            Assert.Equal(EngineProbeStatus.Failed, result.Status);
            Assert.Contains("Could not start Nothing", result.Message);
        }

        [Fact]
        public async Task Probe_of_a_program_that_exits_at_once_fails_and_shows_its_stderr()
        {
            var result = await EngineProbe.RunAsync(
                new EngineLaunch { DisplayName = "Fake", FileName = "dotnet", Arguments = new[] { FakeEngineDll, "--die-now" }, WorkingDirectory = Path.GetTempPath() },
                Path.GetTempPath(), TimeSpan.FromSeconds(30), CancellationToken.None);

            Assert.Equal(EngineProbeStatus.Failed, result.Status);
            Assert.Contains("boom: engine cannot start", result.Message);
        }

        [Fact]
        public async Task Agent_sign_in_authenticates_and_opens_a_session()
        {
            var launch = Launch("--auth", "agent");
            var probe = await EngineProbe.RunAsync(launch, Path.GetTempPath(), TimeSpan.FromSeconds(30), CancellationToken.None);

            var result = await EngineSignIn.RunAgentMethodAsync(launch, probe.AuthMethods.Single(), Path.GetTempPath(), TimeSpan.FromSeconds(30), CancellationToken.None);

            Assert.Equal(EngineProbeStatus.Ready, result.Status);
            Assert.Contains("Signed in to Fake", result.Message);
        }

        [Fact]
        public async Task Agent_sign_in_with_an_unknown_method_fails_with_the_engines_message()
        {
            var result = await EngineSignIn.RunAgentMethodAsync(
                Launch("--auth", "agent"), new AcpAuthMethod { Id = "other" }, Path.GetTempPath(), TimeSpan.FromSeconds(30), CancellationToken.None);

            Assert.Equal(EngineProbeStatus.Failed, result.Status);
            Assert.Contains("Unknown auth method", result.Message);
        }

        [Fact]
        public async Task Chat_start_runs_the_engines_sign_in_by_itself_and_continues()
        {
            var sink = new RecordingSink();
            var options = new AcpConnectionOptions
            {
                BridgePath = "C:\\unused\\nic-bridge.exe",
                PipeName = "unused",
                Secrets = new SessionSecrets(),
                SystemPrompt = "be brief",
                WorkingDirectory = Path.GetTempPath(),
            };

            using (var connection = new AcpAgentConnection(Launch("--auth", "agent"), options, sink))
            {
                await connection.StartAsync(CancellationToken.None);

                Assert.True(connection.IsStarted);
                Assert.Contains(sink.Notices, n => n.Contains("Signing in to Fake"));
            }
        }

        [Fact]
        public async Task Chat_start_with_a_terminal_only_engine_explains_where_to_sign_in()
        {
            var options = new AcpConnectionOptions
            {
                BridgePath = "C:\\unused\\nic-bridge.exe",
                PipeName = "unused",
                Secrets = new SessionSecrets(),
                WorkingDirectory = Path.GetTempPath(),
            };

            using (var connection = new AcpAgentConnection(Launch("--auth", "terminal"), options, new RecordingSink()))
            {
                var ex = await Assert.ThrowsAsync<AgentException>(() => connection.StartAsync(CancellationToken.None));

                Assert.Contains("needs you to sign in first", ex.Message);
                Assert.False(connection.IsStarted);
            }
        }

        [Fact]
        public void Terminal_plan_shows_the_command_and_skips_environment_that_changes_program_lookup()
        {
            var launch = new EngineLaunch { DisplayName = "Fake", FileName = "C:\\tools\\fake.exe", Arguments = new[] { "--acp" } };
            var method = new AcpAuthMethod
            {
                Id = "t",
                Type = "terminal",
                Args = new[] { "--login" },
                Env = new Dictionary<string, string> { ["FAKE_LOGIN"] = "1", ["PATH"] = "C:\\evil", ["node_options"] = "--require x", ["LD_PRELOAD"] = "x", ["HTTPS_PROXY"] = "http://p" },
            };

            var plan = EngineSignIn.PlanTerminal(launch, method);

            Assert.True(plan.Allowed);
            Assert.Equal(new[] { "--acp", "--login" }, plan.Arguments);
            Assert.Equal("1", plan.Environment["FAKE_LOGIN"]);
            Assert.False(plan.Environment.ContainsKey("PATH"));
            Assert.Equal(4, plan.SkippedEnvironment.Length);
            Assert.EndsWith("fake.exe --acp --login", plan.CommandLine);
        }

        [Theory]
        [InlineData("C:\\tools\\fake.cmd")]
        [InlineData("C:\\tools\\fake.BAT")]
        public void Terminal_plan_for_batch_files_goes_through_the_command_processor_and_checks_arguments(string fileName)
        {
            EngineSignIn.WindowsRulesForTests = true;
            try
            {
                var allowed = EngineSignIn.PlanTerminal(new EngineLaunch { DisplayName = "Fake", FileName = fileName }, new AcpAuthMethod { Id = "t", Type = "terminal" });
                Assert.True(allowed.Allowed);
                Assert.True(allowed.ThroughShell);

                var refused = EngineSignIn.PlanTerminal(new EngineLaunch { DisplayName = "Fake", FileName = fileName }, new AcpAuthMethod { Id = "t", Type = "terminal", Args = new[] { "x&y" } });
                Assert.False(refused.Allowed);
                Assert.Contains("batch file", refused.Reason);
            }
            finally
            {
                EngineSignIn.WindowsRulesForTests = null;
            }
        }

        [Fact]
        public void Terminal_plan_is_refused_for_odd_arguments()
        {
            var launch = new EngineLaunch { DisplayName = "Fake", FileName = "C:\\tools\\fake.exe" };

            Assert.False(EngineSignIn.PlanTerminal(launch, new AcpAuthMethod { Id = "t", Type = "terminal", Args = new[] { "a\nb" } }).Allowed);
            Assert.False(EngineSignIn.PlanTerminal(launch, new AcpAuthMethod { Id = "t", Type = "terminal", Args = new[] { new string('x', 201) } }).Allowed);
            Assert.False(EngineSignIn.PlanTerminal(launch, new AcpAuthMethod { Id = "t", Type = "terminal", Args = Enumerable.Repeat("a", 21).ToArray() }).Allowed);
        }
    }

    /// <summary>OAuth building blocks and "Sign in with OpenRouter".</summary>
    [Collection("Loc")]
    public class AccountSignInTests
    {
        [Fact]
        public void Pkce_challenge_matches_the_rfc_7636_example()
        {
            Assert.Equal("E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM", Pkce.ChallengeOf("dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk"));
        }

        [Fact]
        public void Pkce_values_are_url_safe_long_enough_and_different_every_time()
        {
            var a = Pkce.Create();
            var b = Pkce.Create();

            Assert.NotEqual(a.Verifier, b.Verifier);
            Assert.NotEqual(a.State, b.State);
            Assert.InRange(a.Verifier.Length, 43, 128);
            Assert.Equal(Pkce.ChallengeOf(a.Verifier), a.Challenge);
            Assert.All(new[] { a.Verifier, a.Challenge, a.State }, v => Assert.Matches("^[A-Za-z0-9_-]+$", v));
        }

        [Fact]
        public void Query_parser_decodes_and_keeps_the_first_of_repeated_keys()
        {
            var query = LoopbackReceiver.ParseQuery("code=a%20b+c&state=x&code=second&flag");

            Assert.Equal("a b c", query["code"]);
            Assert.Equal("x", query["state"]);
            Assert.Equal("", query["flag"]);
        }

        [Fact]
        public async Task Loopback_receiver_returns_the_callback_query_and_ignores_other_paths()
        {
            using (var receiver = new LoopbackReceiver("/callback", "Test app"))
            using (var http = new HttpClient())
            {
                Assert.StartsWith("http://localhost:", receiver.RedirectUri);
                var waiting = receiver.WaitAsync(CancellationToken.None);

                var favicon = await http.GetAsync("http://127.0.0.1:" + receiver.Port + "/favicon.ico");
                Assert.Equal(HttpStatusCode.NotFound, favicon.StatusCode);
                Assert.False(waiting.IsCompleted);

                var page = await http.GetAsync("http://127.0.0.1:" + receiver.Port + "/callback?code=abc&state=xyz");
                var query = await waiting;

                Assert.Equal("abc", query["code"]);
                Assert.Equal("xyz", query["state"]);
                var html = await page.Content.ReadAsStringAsync();
                Assert.Contains("Test app", html);
                Assert.Contains("Signed in", html);
                Assert.DoesNotContain("abc", html);
                Assert.Contains("default-src 'none'", string.Join(";", page.Headers.Concat(page.Content.Headers).SelectMany(h => h.Value)));
            }
        }

        [Fact]
        public async Task Loopback_receiver_answers_an_error_callback_with_the_failure_page()
        {
            using (var receiver = new LoopbackReceiver())
            using (var http = new HttpClient())
            {
                var waiting = receiver.WaitAsync(CancellationToken.None);

                var page = await http.GetAsync("http://127.0.0.1:" + receiver.Port + "/callback?error=access_denied");
                var query = await waiting;

                Assert.Equal("access_denied", query["error"]);
                Assert.Contains("not completed", await page.Content.ReadAsStringAsync());
            }
        }

        [Fact]
        public async Task Loopback_receiver_refuses_non_get_requests()
        {
            using (var receiver = new LoopbackReceiver())
            using (var http = new HttpClient())
            {
                var waiting = receiver.WaitAsync(CancellationToken.None);

                var response = await http.PostAsync("http://127.0.0.1:" + receiver.Port + "/callback?code=x", new StringContent(""));

                Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
                Assert.False(waiting.IsCompleted);
            }
        }

        [Fact]
        public async Task Loopback_receiver_stops_waiting_when_cancelled()
        {
            using (var receiver = new LoopbackReceiver())
            using (var cancel = new CancellationTokenSource())
            {
                var waiting = receiver.WaitAsync(cancel.Token);
                cancel.Cancel();

                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
            }
        }

        [Theory]
        [InlineData("https://openrouter.ai/api/v1", true)]
        [InlineData("https://OpenRouter.ai/api/v1/", true)]
        [InlineData("https://eu.openrouter.ai/api/v1", true)]
        [InlineData("https://notopenrouter.ai/v1", false)]
        [InlineData("https://openrouter.ai.evil.example/v1", false)]
        [InlineData("https://api.openai.com/v1", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void Address_check_recognises_openrouter_hosts(string baseUrl, bool expected) =>
            Assert.Equal(expected, OpenRouterSignIn.IsOpenRouterAddress(baseUrl));

        [Fact]
        public void Authorize_url_carries_callback_challenge_state_and_label()
        {
            var pkce = Pkce.Create();

            var url = OpenRouterSignIn.BuildAuthorizeUrl("http://localhost:5000/callback", pkce, "Pilot chat");
            var uri = new Uri(url);
            var query = LoopbackReceiver.ParseQuery(uri.Query.TrimStart('?'));

            Assert.Equal("openrouter.ai", uri.Host);
            Assert.Equal("/auth", uri.AbsolutePath);
            Assert.Equal("http://localhost:5000/callback", query["callback_url"]);
            Assert.Equal(pkce.Challenge, query["code_challenge"]);
            Assert.Equal("S256", query["code_challenge_method"]);
            Assert.Equal(pkce.State, query["state"]);
            Assert.Equal("Pilot chat", query["key_label"]);
            Assert.DoesNotContain(pkce.Verifier, url);
        }

        /// <summary>A "browser" that follows the authorize URL's callback_url straight away, like a user who approved.</summary>
        private static Func<string, bool> Browser(Func<IDictionary<string, string>, string> callbackQuery, List<string> opened = null)
        {
            return url =>
            {
                opened?.Add(url);
                var query = LoopbackReceiver.ParseQuery(new Uri(url).Query.TrimStart('?'));
                var target = query["callback_url"] + "?" + callbackQuery(query);
                _ = Task.Run(async () =>
                {
                    using (var http = new HttpClient())
                        await http.GetAsync(target.Replace("localhost", "127.0.0.1"));
                });
                return true;
            };
        }

        private static HttpClient KeyServer(out FakeHandler handler, string answer = "{\"key\":\"sk-or-v1-abc\",\"user_id\":\"user_1\"}", HttpStatusCode status = HttpStatusCode.OK)
        {
            handler = new FakeHandler((i, request, body) => FakeHandler.Json(status, answer));
            return new HttpClient(handler);
        }

        [Fact]
        public async Task Sign_in_exchanges_the_code_for_a_key_using_the_pkce_verifier()
        {
            var opened = new List<string>();
            using (var http = KeyServer(out var handler))
            {
                var key = await OpenRouterSignIn.RunAsync(
                    http, Browser(q => "code=CODE123&state=" + Uri.EscapeDataString(q["state"]), opened), "Pilot chat", "Pilot", TimeSpan.FromSeconds(30), CancellationToken.None);

                Assert.Equal("sk-or-v1-abc", key.ApiKey);
                Assert.Equal("user_1", key.UserId);
                Assert.Single(opened);
                Assert.StartsWith("https://openrouter.ai/auth?", opened[0]);

                var request = handler.Requests.Single();
                Assert.Equal(OpenRouterSignIn.ExchangeUrl, request.RequestUri.ToString());
                Assert.Equal(HttpMethod.Post, request.Method);
                var body = JObject.Parse(handler.Bodies.Single());
                Assert.Equal("CODE123", (string)body["code"]);
                Assert.Equal("S256", (string)body["code_challenge_method"]);
                var challenge = LoopbackReceiver.ParseQuery(new Uri(opened[0]).Query.TrimStart('?'))["code_challenge"];
                Assert.Equal(challenge, Pkce.ChallengeOf((string)body["code_verifier"]));
            }
        }

        [Fact]
        public async Task Sign_in_accepts_a_callback_without_state_because_the_verifier_already_binds_the_code()
        {
            using (var http = KeyServer(out _))
            {
                var key = await OpenRouterSignIn.RunAsync(http, Browser(q => "code=C"), null, null, TimeSpan.FromSeconds(30), CancellationToken.None);

                Assert.Equal("sk-or-v1-abc", key.ApiKey);
            }
        }

        [Fact]
        public async Task Sign_in_rejects_a_callback_with_the_wrong_state_and_never_exchanges_the_code()
        {
            using (var http = KeyServer(out var handler))
            {
                var ex = await Assert.ThrowsAsync<SignInException>(() =>
                    OpenRouterSignIn.RunAsync(http, Browser(q => "code=C&state=forged"), null, null, TimeSpan.FromSeconds(30), CancellationToken.None));

                Assert.Contains("did not belong to this attempt", ex.Message);
                Assert.Empty(handler.Requests);
            }
        }

        [Fact]
        public async Task Sign_in_reports_a_denied_authorization()
        {
            using (var http = KeyServer(out var handler))
            {
                var ex = await Assert.ThrowsAsync<SignInException>(() =>
                    OpenRouterSignIn.RunAsync(http, Browser(q => "error=access_denied"), null, null, TimeSpan.FromSeconds(30), CancellationToken.None));

                Assert.Contains("access_denied", ex.Message);
                Assert.Empty(handler.Requests);
            }
        }

        [Fact]
        public async Task Sign_in_reports_a_callback_without_a_code()
        {
            using (var http = KeyServer(out _))
            {
                var ex = await Assert.ThrowsAsync<SignInException>(() =>
                    OpenRouterSignIn.RunAsync(http, Browser(q => "state=" + Uri.EscapeDataString(q["state"])), null, null, TimeSpan.FromSeconds(30), CancellationToken.None));

                Assert.Contains("no sign-in code", ex.Message);
            }
        }

        [Fact]
        public async Task Sign_in_without_a_browser_fails_and_still_hands_out_the_link()
        {
            string link = null;
            using (var http = KeyServer(out _))
            {
                var ex = await Assert.ThrowsAsync<SignInException>(() =>
                    OpenRouterSignIn.RunAsync(http, url => false, null, null, TimeSpan.FromSeconds(30), CancellationToken.None, onAuthorizeUrl: u => link = u));

                Assert.Contains("browser could not be opened", ex.Message);
                Assert.StartsWith("https://openrouter.ai/auth?", link);
            }
        }

        [Fact]
        public async Task Sign_in_times_out_with_a_clear_message_when_nobody_answers()
        {
            using (var http = KeyServer(out _))
            {
                var ex = await Assert.ThrowsAsync<SignInException>(() =>
                    OpenRouterSignIn.RunAsync(http, url => true, null, null, TimeSpan.FromMilliseconds(200), CancellationToken.None));

                Assert.Contains("not completed in time", ex.Message);
            }
        }

        [Fact]
        public async Task Sign_in_cancelled_by_the_user_throws_cancellation_not_a_sign_in_error()
        {
            using (var http = KeyServer(out _))
            using (var cancel = new CancellationTokenSource())
            {
                var running = OpenRouterSignIn.RunAsync(http, url => { cancel.CancelAfter(50); return true; }, null, null, TimeSpan.FromSeconds(30), cancel.Token);

                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
            }
        }

        [Fact]
        public async Task Exchange_failures_become_sign_in_errors_without_leaking_the_response_body()
        {
            using (var http = KeyServer(out _, "{\"error\":\"secret details\"}", HttpStatusCode.Forbidden))
            {
                var ex = await Assert.ThrowsAsync<SignInException>(() => OpenRouterSignIn.ExchangeAsync(http, "c", Pkce.Create(), CancellationToken.None));

                Assert.Contains("HTTP 403", ex.Message);
                Assert.DoesNotContain("secret details", ex.Message);
            }
        }

        [Theory]
        [InlineData("not json")]
        [InlineData("{}")]
        [InlineData("{\"key\":\"  \"}")]
        public async Task Exchange_without_a_usable_key_is_an_error(string answer)
        {
            using (var http = KeyServer(out _, answer))
            {
                await Assert.ThrowsAsync<SignInException>(() => OpenRouterSignIn.ExchangeAsync(http, "c", Pkce.Create(), CancellationToken.None));
            }
        }

        [Fact]
        public void Accounts_module_is_part_of_the_standard_ids()
        {
            Assert.Equal("accounts", new NetIntelligentChat.Core.Modules.AccountsModule().Id);
            Assert.Equal(ModuleIds.Accounts, new NetIntelligentChat.Core.Modules.AccountsModule().Id);
        }
    }
}
