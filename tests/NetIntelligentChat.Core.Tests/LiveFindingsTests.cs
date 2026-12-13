using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Acp;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.Extensions;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Rpc;
using NetIntelligentChat.Core.Settings;
using Xunit;

namespace NetIntelligentChat.Core.Tests
{
    /// <summary>
    /// What was found when the catalog CLIs were started for real (2026-12-13): the sign-in methods they really offer, programs that open a session
    /// without being signed in, models that arrive as a session option, and Windows launch details.
    /// </summary>
    [Collection("Loc")]
    public class LiveFindingsTests
    {
        private static string FakeEngineDll => Path.Combine(AppContext.BaseDirectory, "fake-engine", "NetIntelligentChat.FakeEngine.dll");

        private static EngineLaunch Launch(params string[] arguments) => new EngineLaunch
        {
            DisplayName = "Fake",
            FileName = "dotnet",
            Arguments = new[] { FakeEngineDll }.Concat(arguments).ToArray(),
            WorkingDirectory = Path.GetTempPath(),
        };

        // ---- sign-in methods as the real programs list them ----

        // Codex (@agentclientprotocol/codex-acp 2.14.1): the API key method comes first, the ChatGPT one is the one that opens a login page.
        private const string CodexMethods = @"[
            { ""id"": ""api-key"", ""name"": ""API Key"", ""description"": ""Use an API key to authenticate"", ""_meta"": { ""api-key"": { ""provider"": ""openai"" } } },
            { ""id"": ""chat-gpt"", ""name"": ""ChatGPT"", ""description"": ""Use ChatGPT to authenticate"" } ]";

        // Gemini CLI 0.73.0.
        private const string GeminiMethods = @"[
            { ""id"": ""oauth-personal"", ""name"": ""Log in with Google"", ""description"": ""Log in with your Google account"" },
            { ""id"": ""gemini-api-key"", ""name"": ""Gemini API key"", ""description"": ""Use an API key with Gemini Developer API"", ""_meta"": { ""api-key"": { ""provider"": ""google"" } } },
            { ""id"": ""vertex-ai"", ""name"": ""Vertex AI"", ""description"": ""Use an API key with Vertex AI GenAI API"" },
            { ""id"": ""gateway"", ""name"": ""AI API Gateway"", ""description"": ""Use a custom AI API Gateway"" } ]";

        // GitHub Copilot CLI 1.0.125: no type, the console sign-in is described in _meta.
        private const string CopilotMethods = @"[
            { ""id"": ""copilot-login"", ""name"": ""Log in with Copilot CLI"", ""description"": ""Run `copilot login` in the terminal"",
              ""_meta"": { ""terminal-auth"": { ""command"": ""CMD_PATH"", ""args"": [ ""login"" ], ""label"": ""Copilot Login"" } } } ]";

        // Kimi Code 2.9: a standard terminal method and the same thing in _meta.
        private const string KimiMethods = @"[
            { ""id"": ""login"", ""type"": ""terminal"", ""name"": ""Login with Kimi account"", ""description"": ""Open the device-code login flow in a terminal."", ""args"": [ ""--login"" ], ""env"": {},
              ""_meta"": { ""terminal-auth"": { ""type"": ""terminal"", ""command"": ""/x/kimi"", ""args"": [ ""login"" ], ""env"": {} } } } ]";

        // Qwen Code 0.29: an OpenAI-compatible key from the environment.
        private const string QwenMethods = @"[
            { ""id"": ""openai"", ""name"": ""Use OpenAI API key"", ""description"": ""Requires setting the `OPENAI_API_KEY` environment variable"", ""_meta"": { ""type"": ""terminal"", ""args"": [ ""--auth-type=openai"" ] } } ]";

        // claude-agent-acp 0.117.
        private const string ClaudeMethods = @"[
            { ""id"": ""claude-login"", ""name"": ""Log in with Claude"", ""description"": ""Run `claude /login` in the terminal"", ""type"": ""terminal"", ""args"": [ ""--cli"" ] },
            { ""id"": ""console-login"", ""name"": ""Anthropic Console"", ""description"": ""Use Anthropic Console (API usage billing)"", ""type"": ""terminal"", ""args"": [ ""--cli"", ""auth"", ""login"", ""--console"" ] } ]";

        [Fact]
        public void Codex_signs_in_with_the_ChatGPT_page_never_with_the_key_method_that_comes_first()
        {
            var methods = AcpClient.ParseAuthMethods(JArray.Parse(CodexMethods));

            Assert.True(methods[0].NeedsKey);
            Assert.Equal(AcpAuthKind.ApiKey, methods[0].Kind);
            var choice = EngineSignIn.Choose(new EngineLaunch(), methods);
            Assert.Equal(AcpAuthKind.Browser, choice.Kind);
            Assert.Equal("chat-gpt", choice.Method.Id);
        }

        [Fact]
        public void Gemini_signs_in_with_Google_and_the_key_methods_are_recognised()
        {
            var methods = AcpClient.ParseAuthMethods(JArray.Parse(GeminiMethods));

            Assert.Equal(new[] { AcpAuthKind.Browser, AcpAuthKind.ApiKey, AcpAuthKind.ApiKey, AcpAuthKind.ApiKey }, methods.Select(m => m.Kind).ToArray());
            Assert.Equal("oauth-personal", EngineSignIn.Choose(new EngineLaunch(), methods).Method.Id);
        }

        [Fact]
        public void Copilot_console_sign_in_comes_from_the_meta_hint_and_runs_the_native_program()
        {
            using (var dir = new TempDirectory())
            {
                var native = Path.Combine(dir.Path, "copilot-native");
                File.WriteAllText(native, "x");
                var methods = AcpClient.ParseAuthMethods(JArray.Parse(CopilotMethods.Replace("CMD_PATH", native.Replace("\\", "\\\\"))));

                Assert.True(methods[0].IsTerminal);
                Assert.Equal(native, methods[0].Command);
                Assert.Equal(new[] { "login" }, methods[0].Args);

                // The engine itself was started through a batch shim with --acp: the sign-in must not reuse either.
                var launch = new EngineLaunch { DisplayName = "Copilot", FileName = "C:\\npm\\copilot.cmd", Arguments = new[] { "--acp" } };
                var choice = EngineSignIn.Choose(launch, methods);
                Assert.Equal(AcpAuthKind.Terminal, choice.Kind);
                var plan = EngineSignIn.PlanTerminal(launch, choice.Method);
                Assert.True(plan.Allowed);
                Assert.Equal(native, plan.FileName);
                Assert.Equal(new[] { "login" }, plan.Arguments);
                Assert.False(plan.ThroughShell);
            }
        }

        [Fact]
        public void A_meta_command_that_is_not_on_this_computer_is_refused()
        {
            var methods = AcpClient.ParseAuthMethods(JArray.Parse(CopilotMethods.Replace("CMD_PATH", "C:\\\\nowhere\\\\copilot.exe")));

            var plan = EngineSignIn.PlanTerminal(new EngineLaunch { DisplayName = "Copilot", FileName = "copilot" }, methods[0]);

            Assert.False(plan.Allowed);
            Assert.Contains("not on this computer", plan.Reason);
        }

        [Fact]
        public void Kimi_uses_its_standard_terminal_method_and_appends_the_arguments_to_the_engine_invocation()
        {
            var methods = AcpClient.ParseAuthMethods(JArray.Parse(KimiMethods));

            Assert.Null(methods[0].Command);
            var plan = EngineSignIn.PlanTerminal(new EngineLaunch { DisplayName = "Kimi", FileName = "C:\\tools\\kimi.exe", Arguments = new[] { "acp" } }, methods[0]);
            Assert.Equal(new[] { "acp", "--login" }, plan.Arguments);
        }

        [Fact]
        public void Qwen_asks_for_a_key_and_names_the_variable()
        {
            var methods = AcpClient.ParseAuthMethods(JArray.Parse(QwenMethods));

            Assert.Equal(AcpAuthKind.ApiKey, methods[0].Kind);
            Assert.Equal(new[] { "OPENAI_API_KEY" }, methods[0].Variables);
            var choice = EngineSignIn.Choose(new EngineLaunch(), methods);
            Assert.Null(choice.Kind);
            Assert.Equal(new[] { "OPENAI_API_KEY" }, choice.Variables);
        }

        [Fact]
        public void The_catalog_can_limit_which_methods_run_and_adds_its_own_console_command()
        {
            var methods = AcpClient.ParseAuthMethods(JArray.Parse(ClaudeMethods));

            Assert.Equal("claude-login", EngineSignIn.Choose(new EngineLaunch(), methods).Method.Id);
            var onlyConsole = EngineSignIn.Choose(new EngineLaunch { AllowedAuthMethods = new[] { "console-login" } }, methods);
            Assert.Equal("console-login", onlyConsole.Method.Id);

            var none = EngineSignIn.Choose(new EngineLaunch { AllowedAuthMethods = new string[0] }, methods);
            Assert.Null(none.Kind);

            var fallback = EngineSignIn.Choose(new EngineLaunch
            {
                AllowedAuthMethods = new string[0],
                ConsoleSignIn = new EngineLaunch { DisplayName = "Kilo", FileName = "C:\\npm\\kilo.cmd", Arguments = new[] { "auth", "login" } },
            }, methods);
            Assert.Equal(AcpAuthKind.Terminal, fallback.Kind);
            Assert.Equal("C:\\npm\\kilo.cmd", fallback.Method.Command);
            Assert.Equal(new[] { "auth", "login" }, fallback.Method.Args);
        }

        // ---- the console sign-in on Windows ----

        [Fact]
        public void A_batch_shim_may_run_a_console_sign_in_when_everything_is_plain()
        {
            EngineSignIn.WindowsRulesForTests = true;
            try
            {
                var method = new AcpAuthMethod { Id = "t", Type = "terminal", Args = new[] { "--login" } };
                var plan = EngineSignIn.PlanTerminal(new EngineLaunch { DisplayName = "Kimi", FileName = "C:\\Users\\Test User\\AppData\\Roaming\\npm\\kimi.cmd", Arguments = new[] { "acp" } }, method);

                Assert.True(plan.Allowed);
                Assert.True(plan.ThroughShell);
                Assert.Equal(new[] { "acp", "--login" }, plan.Arguments);
            }
            finally
            {
                EngineSignIn.WindowsRulesForTests = null;
            }
        }

        [Theory]
        [InlineData("C:\\npm\\kimi.cmd", "--login&calc")]
        [InlineData("C:\\npm\\kimi.cmd", "%PATH%")]
        [InlineData("C:\\npm\\kimi.cmd", "a|b")]
        [InlineData("C:\\npm\\kimi.cmd", "say \"x\"")]
        [InlineData("C:\\npm\\kimi.exe", "--login&calc")]
        [InlineData("C:\\npm & calc\\kimi.cmd", "--login")]
        public void Characters_that_cmd_exe_treats_specially_are_refused_on_Windows(string program, string argument)
        {
            EngineSignIn.WindowsRulesForTests = true;
            try
            {
                var plan = EngineSignIn.PlanTerminal(new EngineLaunch { DisplayName = "Kimi", FileName = program }, new AcpAuthMethod { Id = "t", Type = "terminal", Args = new[] { argument } });

                Assert.False(plan.Allowed);
                Assert.Contains("not plain enough", plan.Reason);
            }
            finally
            {
                EngineSignIn.WindowsRulesForTests = null;
            }
        }

        [Theory]
        [InlineData(true, "npx.cmd")]
        [InlineData(false, "npx")]
        public void The_npm_shim_with_a_Windows_extension_wins_over_the_bare_script_on_Windows(bool windows, string expected)
        {
            using (var dir = new TempDirectory())
            {
                foreach (var name in new[] { "npx", "npx.cmd", "npx.ps1" })
                    File.WriteAllText(Path.Combine(dir.Path, name), "x");

                Assert.Equal(Path.Combine(dir.Path, expected), McpExtensions.ResolveCommand("npx", dir.Path, windows));
            }
        }

        // ---- models as a session option ----

        [Fact]
        public void Models_are_read_from_the_model_option_flat_or_in_groups()
        {
            var info = new AcpSessionInfo();
            AcpClient.ReadModelOption(JArray.Parse(@"[
                { ""id"": ""mode"", ""category"": ""mode"", ""type"": ""select"", ""currentValue"": ""a"", ""options"": [ { ""value"": ""a"", ""name"": ""A"" } ] },
                { ""id"": ""model"", ""category"": ""model"", ""type"": ""select"", ""currentValue"": ""sonnet"", ""options"": [
                    { ""value"": ""opus"", ""name"": ""Opus"" },
                    { ""group"": ""g"", ""name"": ""More"", ""options"": [ { ""value"": ""sonnet"", ""name"": ""Sonnet"" }, { ""value"": ""haiku"", ""name"": ""Haiku"" } ] } ] } ]"), info);

            Assert.Equal("model", info.ModelOptionId);
            Assert.Equal("sonnet", info.CurrentModelId);
            Assert.Equal(new[] { "opus", "sonnet", "haiku" }, info.Models.Select(m => m.Id).ToArray());
        }

        [Fact]
        public async Task A_model_offered_as_a_session_option_is_chosen_with_set_config_option()
        {
            using (var dir = new TempDirectory())
            {
                var launch = Launch("--config-options");
                var sink = new RecordingAnswer();
                var peerProcess = EngineProcess.Start(launch);
                try
                {
                    var peer = new JsonRpcPeer(peerProcess.Output, peerProcess.Input);
                    var acp = new AcpClient(peer, sink);
                    peer.Start();
                    await acp.InitializeAsync("test", "1", CancellationToken.None);
                    var info = await acp.NewSessionAsync(dir.Path, new AcpMcpServer[0], CancellationToken.None);
                    Assert.Equal("model", info.ModelOptionId);
                    Assert.Equal(new[] { "m1", "m2" }, info.Models.Select(m => m.Id).ToArray());

                    await acp.SelectModelAsync(info, "m2", CancellationToken.None);
                    await acp.PromptAsync(info.SessionId, "model", CancellationToken.None);
                    Assert.Equal("model=m2", sink.Text);
                }
                finally
                {
                    peerProcess.Dispose();
                }
            }
        }

        // ---- the Check button proves that the program answers ----

        [Fact]
        public async Task A_program_that_answers_the_test_message_is_ready_and_says_how_long_it_took()
        {
            var result = await EngineProbe.RunAsync(Launch(), Path.GetTempPath(), TimeSpan.FromSeconds(30), CancellationToken.None, "echo OK");

            Assert.Equal(EngineProbeStatus.Ready, result.Status);
            Assert.Contains("answered the test message", result.Message);
        }

        [Fact]
        public async Task A_program_that_opens_a_session_but_has_no_key_is_reported_as_not_signed_in_with_the_reason_from_data()
        {
            var result = await EngineProbe.RunAsync(Launch(), Path.GetTempPath(), TimeSpan.FromSeconds(30), CancellationToken.None, "noauth now");

            Assert.Equal(EngineProbeStatus.SignInRequired, result.Status);
            Assert.Contains("No API key found", result.Message);
        }

        [Fact]
        public async Task A_sign_in_error_sent_as_the_answer_text_is_recognised()
        {
            var result = await EngineProbe.RunAsync(Launch(), Path.GetTempPath(), TimeSpan.FromSeconds(30), CancellationToken.None, "textauth now");

            Assert.Equal(EngineProbeStatus.SignInRequired, result.Status);
            Assert.Contains("not signed in", result.Message);
        }

        [Fact]
        public async Task A_program_that_ends_the_turn_without_text_has_not_answered()
        {
            var result = await EngineProbe.RunAsync(Launch(), Path.GetTempPath(), TimeSpan.FromSeconds(30), CancellationToken.None, "silent now");

            Assert.Equal(EngineProbeStatus.Failed, result.Status);
            Assert.Contains("sent no answer", result.Message);
        }

        [Fact]
        public async Task Without_a_test_message_the_probe_stays_a_handshake_only()
        {
            var result = await EngineProbe.RunAsync(Launch(), Path.GetTempPath(), TimeSpan.FromSeconds(30), CancellationToken.None);

            Assert.Equal(EngineProbeStatus.Ready, result.Status);
            Assert.DoesNotContain("test message", result.Message);
        }

        [Fact]
        public void The_reason_an_engine_keeps_in_data_is_shown_with_its_error()
        {
            var error = new JsonRpcException(-32603, "Internal error", JObject.Parse(@"{ ""details"": ""No API key found for unknown."" }"));

            Assert.Equal("Internal error: No API key found for unknown.", AcpClient.Describe(error));
            Assert.Equal("boom", AcpClient.Describe(new JsonRpcException(-32603, "boom")));
            Assert.Equal("Authentication required", AcpClient.Describe(new JsonRpcException(-32000, "Authentication required", JObject.Parse(@"{ ""details"": ""authentication required"" }"))));
        }

        [Fact]
        public void The_reason_may_be_a_plain_string_or_nested_in_data()
        {
            Assert.Equal("Internal error: GOOSE_PROVIDER is not set", AcpClient.Describe(new JsonRpcException(-32603, "Internal error", new Newtonsoft.Json.Linq.JValue("GOOSE_PROVIDER is not set"))));
            Assert.Equal("Internal error: no provider", AcpClient.Describe(new JsonRpcException(-32603, "Internal error", JObject.Parse(@"{ ""error"": { ""message"": ""no provider"" } }"))));
            Assert.Equal("Authentication required", AcpClient.Describe(new JsonRpcException(-32000, "Authentication required", JObject.Parse(@"{ ""authMethods"": [ { ""id"": ""x"" } ] }"))));
        }

        // ---- catalog entries as found on a real computer ----

        [Fact]
        public void Junie_is_found_as_a_batch_file_and_started_through_the_command_processor()
        {
            var junie = CliCatalog.Find(CliCatalog.BuiltIn, "junie");
            Assert.Contains("junie.bat", junie.Executables);

            using (var bin = new TempDirectory())
            {
                var file = Path.Combine(bin.Path, "junie.bat");
                File.WriteAllText(file, "");
                var result = CliLauncher.Resolve(junie, new ChatSettings(), bin.Path, null);
                Assert.Equal(CliAvailability.Installed, result.Availability);
                Assert.Equal(file, result.FileName);
            }
        }

        [Fact]
        public void The_Cursor_installer_folder_is_searched()
        {
            var directories = EngineLocator.WellKnownDirectories(@"C:\Users\a", @"C:\Users\a\AppData\Roaming", @"C:\Users\a\AppData\Local").ToArray();
            Assert.Contains(directories, d => d.Replace('/', '\\').EndsWith("cursor-agent", StringComparison.OrdinalIgnoreCase));
        }

        [Fact]
        public void Claude_signs_in_only_with_the_Console_account_and_Kilo_ignores_its_empty_ACP_method()
        {
            var claude = CliCatalog.Find(CliCatalog.BuiltIn, "claude");
            Assert.Equal(new[] { "console-login" }, claude.AuthMethods);

            var kilo = CliCatalog.Find(CliCatalog.BuiltIn, "kilo");
            Assert.Empty(kilo.AuthMethods);
            Assert.Equal(new[] { "auth", "login" }, kilo.LoginArguments);

            // the sign-in of the catalog is used when every ACP method is left out
            var launch = new EngineLaunch
            {
                DisplayName = "Kilo",
                FileName = "kilo",
                AllowedAuthMethods = kilo.AuthMethods,
                ConsoleSignIn = new EngineLaunch { DisplayName = "Kilo", FileName = "kilo", Arguments = kilo.LoginArguments },
            };
            var choice = EngineSignIn.Choose(launch, new[] { new AcpAuthMethod { Id = "kilo-login", Name = "Login" } });
            Assert.Equal(AcpAuthKind.Terminal, choice.Kind);
            Assert.Equal(new[] { "auth", "login" }, choice.Method.Args);
        }

        [Fact]
        public void Qwen_signs_in_on_its_own_screen_in_a_console_window_because_ACP_offers_only_the_key()
        {
            var qwen = CliCatalog.Find(CliCatalog.BuiltIn, "qwen");
            Assert.True(qwen.LoginInteractive);
            Assert.Empty(qwen.LoginArguments);

            using (var dir = new TempDirectory())
            {
                var program = Path.Combine(dir.Path, "qwen.cmd");
                File.WriteAllText(program, "@echo off");
                var launch = EngineProfiles.Build(new EngineBuildContext
                {
                    Settings = new ChatSettings { EngineId = "qwen" },
                    Paths = new ChatPaths(Path.Combine(dir.Path, "root")),
                    Profile = TestProfiles.Pilotlike(),
                    BridgePath = "C:\\mod\\nic-bridge.exe",
                    HostEnvironment = new Dictionary<string, string>(),
                    Locate = (id, explicitPath) => program,
                });
                Assert.NotNull(launch.ConsoleSignIn);
                Assert.Equal(program, launch.ConsoleSignIn.FileName);
                Assert.Empty(launch.ConsoleSignIn.Arguments); // the program itself, with no --acp: its own screen opens

                // what Qwen Code really answers: only the OpenAI key method, which needs a variable the user does not have
                var methods = AcpClient.ParseAuthMethods(JArray.Parse(QwenMethods));
                var choice = EngineSignIn.Choose(launch, methods);
                Assert.Equal(AcpAuthKind.Terminal, choice.Kind);
                var plan = EngineSignIn.PlanTerminal(launch, choice.Method);
                Assert.True(plan.Allowed, plan.Reason);
                Assert.True(plan.ThroughShell);
                Assert.Empty(plan.Arguments);
                Assert.StartsWith("qwen.cmd", plan.CommandLine);
                Assert.Contains("/auth", plan.Note);
                Assert.Contains("browser", plan.Note);
            }
        }

        [Fact]
        public void Only_the_catalog_console_sign_in_carries_a_note_for_the_confirmation()
        {
            var kimi = new EngineLaunch { DisplayName = "Kimi", FileName = "kimi", Arguments = new[] { "acp" } };
            using (var dir = new TempDirectory())
            {
                var plain = new AcpAuthMethod { Id = "other", Type = AcpAuthMethod.TerminalType, Command = Path.Combine(dir.Path, "x"), Description = "An engine's own text" };
                File.WriteAllText(plain.Command, "x");
                Assert.Null(EngineSignIn.PlanTerminal(kimi, plain).Note);
            }
        }

        [Fact]
        public void A_user_entry_can_describe_an_interactive_sign_in_too()
        {
            using (var dir = new TempDirectory())
            {
                var file = Path.Combine(dir.Path, "engines.json");
                File.WriteAllText(file, "{ \"engines\": [ { \"id\": \"mine\", \"name\": \"Mine\", \"executables\": [\"mine\"], \"loginInteractive\": true, \"loginNote\": \"Type /login.\" } ] }");
                var list = CliCatalog.Load(file, out var problems);
                Assert.Empty(problems);
                var mine = CliCatalog.Find(list, "mine");
                Assert.True(mine.LoginInteractive);
                Assert.Equal("Type /login.", mine.LoginNote);
            }
        }

        // ---- desktop editions installed next to (or before) the command-line program ----

        /// <summary>A minimal PE file: only the headers up to the Subsystem field.</summary>
        private static void WriteExe(string path, ushort subsystem)
        {
            var bytes = new byte[0x200];
            bytes[0] = (byte)'M';
            bytes[1] = (byte)'Z';
            BitConverter.GetBytes(0x80).CopyTo(bytes, 0x3C);
            bytes[0x80] = (byte)'P';
            bytes[0x81] = (byte)'E';
            BitConverter.GetBytes((ushort)0x20B).CopyTo(bytes, 0x80 + 24); // PE32+
            BitConverter.GetBytes(subsystem).CopyTo(bytes, 0x80 + 24 + 68);
            File.WriteAllBytes(path, bytes);
        }

        [Fact]
        public void A_window_program_is_a_desktop_application_a_console_program_is_not()
        {
            using (var dir = new TempDirectory())
            {
                var gui = Path.Combine(dir.Path, "gui.exe");
                var console = Path.Combine(dir.Path, "console.exe");
                var text = Path.Combine(dir.Path, "text.exe");
                var script = Path.Combine(dir.Path, "tool.cmd");
                WriteExe(gui, 2);
                WriteExe(console, 3);
                File.WriteAllText(text, "not a program");
                File.WriteAllText(script, "@echo off");

                Assert.True(EngineLocator.IsDesktopApplication(gui));
                Assert.False(EngineLocator.IsDesktopApplication(console));
                Assert.False(EngineLocator.IsDesktopApplication(text));
                Assert.False(EngineLocator.IsDesktopApplication(script));
                Assert.False(EngineLocator.IsDesktopApplication(Path.Combine(dir.Path, "missing.exe")));
            }
        }

        [Fact]
        public void The_search_passes_over_a_desktop_application_and_reports_it()
        {
            using (var desktop = new TempDirectory())
            using (var cli = new TempDirectory())
            {
                WriteExe(Path.Combine(desktop.Path, "qwen.exe"), 2);
                File.WriteAllText(Path.Combine(cli.Path, "qwen.cmd"), "@echo off");
                var path = desktop.Path + Path.PathSeparator + cli.Path;

                var found = EngineLocator.FindByNames(new[] { "qwen.exe", "qwen.cmd" }, null, path, null, out var skipped);
                Assert.Equal(Path.Combine(cli.Path, "qwen.cmd"), found);
                Assert.Equal(Path.Combine(desktop.Path, "qwen.exe"), skipped);

                // only the desktop edition is installed: nothing is found, and the file that was passed over is reported
                Assert.Null(EngineLocator.FindByNames(new[] { "qwen.exe", "qwen.cmd" }, null, desktop.Path, null, out skipped));
                Assert.Equal(Path.Combine(desktop.Path, "qwen.exe"), skipped);
            }
        }

        [Fact]
        public void A_catalog_program_that_is_only_a_desktop_application_is_reported_as_such()
        {
            using (var dir = new TempDirectory())
            {
                WriteExe(Path.Combine(dir.Path, "qwen.exe"), 2);
                var qwen = CliCatalog.Find(CliCatalog.BuiltIn, "qwen");

                var result = CliLauncher.Resolve(qwen, new ChatSettings(), dir.Path, null);

                Assert.Equal(CliAvailability.Missing, result.Availability);
                Assert.Contains("desktop application", result.Message);
                Assert.Contains(Path.Combine(dir.Path, "qwen.exe"), result.Message);
                Assert.Contains("npm install -g @qwen-code/qwen-code", result.Message);
            }
        }

        [Fact]
        public void A_path_in_the_settings_that_points_to_a_desktop_application_is_refused()
        {
            using (var dir = new TempDirectory())
            {
                var exe = Path.Combine(dir.Path, "qwen.exe");
                WriteExe(exe, 2);
                var qwen = CliCatalog.Find(CliCatalog.BuiltIn, "qwen");

                var result = CliLauncher.Resolve(qwen, new ChatSettings { ExecutablePath = exe }, "", null);

                Assert.Equal(CliAvailability.Missing, result.Availability);
                Assert.Contains("desktop application", result.Message);
                Assert.Contains("Clear the path", result.Message);
            }
        }

        [Fact]
        public void OpenCode_desktop_is_not_started_and_the_message_says_where_OpenCode_2_comes_from()
        {
            using (var dir = new TempDirectory())
            {
                WriteExe(Path.Combine(dir.Path, "opencode.exe"), 2);
                var context = new EngineBuildContext
                {
                    Settings = new ChatSettings { EngineId = EngineIds.OpenCode },
                    Paths = new ChatPaths(dir.Path),
                    Profile = new ChatProfile(),
                    PathVariable = dir.Path,
                };

                var error = Assert.Throws<EngineConfigurationException>(() => EngineProfiles.Build(context));

                Assert.Contains("desktop application", error.Message);
                Assert.Contains("opencode.ai/v2/docs", error.Message);
            }
        }

        // ---- a program that opens a session and then says nothing (Kilo without a sign-in) ----

        [Fact]
        public async Task A_silent_program_that_announced_a_sign_in_is_reported_as_waiting_for_it()
        {
            var result = await EngineProbe.RunAsync(Launch("--auth", "announce", "--hang-prompt"), Path.GetTempPath(), TimeSpan.FromSeconds(4), CancellationToken.None, EngineProbe.DefaultTestMessage);

            Assert.Equal(EngineProbeStatus.SignInRequired, result.Status);
            Assert.Contains("may be waiting for you to sign in", result.Message);
            Assert.Contains(result.AuthMethods, m => m.Id == "cli-login"); // the announced method is not lost
        }

        [Fact]
        public async Task A_silent_program_with_a_console_sign_in_of_the_catalog_is_reported_the_same_way()
        {
            var launch = Launch("--hang-prompt");
            launch.ConsoleSignIn = new EngineLaunch { DisplayName = "Fake", FileName = "fake", Arguments = new[] { "login" } };

            var result = await EngineProbe.RunAsync(launch, Path.GetTempPath(), TimeSpan.FromSeconds(4), CancellationToken.None, EngineProbe.DefaultTestMessage);

            Assert.Equal(EngineProbeStatus.SignInRequired, result.Status);
        }

        [Fact]
        public async Task A_silent_program_with_no_way_to_sign_in_just_did_not_answer()
        {
            var result = await EngineProbe.RunAsync(Launch("--hang-prompt"), Path.GetTempPath(), TimeSpan.FromSeconds(4), CancellationToken.None, EngineProbe.DefaultTestMessage);

            Assert.Equal(EngineProbeStatus.Failed, result.Status);
            Assert.Contains("did not answer in 4 seconds", result.Message);
        }

        [Fact]
        public void The_advice_for_known_start_failures_follows_the_program_text()
        {
            var v1 = "Error: Configuration is invalid\n V2 permissions are not supported by OpenCode V1. Use V1 \"permission\" rules or run opencode2.";
            Assert.Contains("OpenCode 2 is needed", EngineHints.Add("Could not start OpenCode: closed", v1));
            Assert.StartsWith("Could not start OpenCode: closed", EngineHints.Add("Could not start OpenCode: closed", v1));

            var goose = "Internal error: Failed to resolve provider and model: Configuration value not found: GOOSE_PROVIDER";
            Assert.Contains("provider/model", EngineHints.Add("Could not start Goose: " + goose, ""));

            Assert.Equal("Something else.", EngineHints.Add("Something else.", "nothing known here"));
        }

        [Fact]
        public void OpenCode_2_is_looked_for_under_its_own_name_first()
        {
            Assert.Equal("opencode2.exe", EngineLocator.ExecutableNames(EngineIds.OpenCode)[0]);
            Assert.Contains("opencode.exe", EngineLocator.ExecutableNames(EngineIds.OpenCode));
        }

        private sealed class RecordingAnswer : IAcpHandler
        {
            private readonly System.Text.StringBuilder _text = new System.Text.StringBuilder();

            public string Text => _text.ToString();

            public void OnUpdate(string sessionId, AcpUpdate update)
            {
                if (update.Kind == AcpUpdateKind.AgentMessage)
                    _text.Append(update.Text);
            }

            public Task<AcpPermissionDecision> OnPermissionAsync(AcpPermissionRequest request, CancellationToken cancellation) =>
                Task.FromResult(AcpPermissionDecision.Cancel());
        }
    }
}
