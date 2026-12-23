using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Acp;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.Claude;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Rpc;
using NetIntelligentChat.Core.Settings;
using Xunit;

namespace NetIntelligentChat.Core.Tests
{
    /// <summary>The chat session against a real process that writes the message stream of the claude program (tests/NetIntelligentChat.FakeEngine/FakeClaude.cs).</summary>
    [Collection("Loc")]
    public class ClaudeSessionTests : IDisposable
    {
        private readonly SessionSecrets _secrets = new SessionSecrets();
        private readonly RecordingSink _sink = new RecordingSink();
        private ChatSession _session;

        internal static EngineLaunch Launch(params string[] flags) => new EngineLaunch
        {
            Protocol = EngineProtocol.ClaudeStream,
            DisplayName = "Claude",
            FileName = "dotnet",
            Arguments = new[] { Path.Combine(AppContext.BaseDirectory, "fake-engine", "NetIntelligentChat.FakeEngine.dll"), "--output-format", "stream-json" }.Concat(flags).ToArray(),
            WorkingDirectory = Path.GetTempPath(),
        };

        private Func<string, JObject, string> _describe;
        private Func<string, bool> _takeDeclined;

        private ChatSession Create(bool askAgent = false, params string[] flags)
        {
            var connection = new ClaudeAgentConnection(Launch(flags), new AcpConnectionOptions
            {
                PipeName = "claude-test-pipe",
                ToolServerName = "pilot",
                Secrets = _secrets,
                AskAgentPermissions = askAgent,
                ReadTools = new[] { "whoami" },
                DescribeTool = _describe,
                TakeDeclined = _takeDeclined,
                WorkingDirectory = Path.GetTempPath(),
            }, _sink);
            return _session = new ChatSession(connection, _sink);
        }

        public void Dispose() => _session?.Dispose();

        [Fact]
        public async Task An_answer_is_shown_once_with_its_thoughts_and_tool_calls()
        {
            await Create().SendAsync("echo hello");

            Assert.Empty(_sink.Errors);
            Assert.Empty(_sink.Notices);
            Assert.Equal("echo: echo hello", _sink.AllText);
            Assert.Equal("thinking", _sink.Thoughts.ToString());
            Assert.Equal(new[] { "tool:t1:whoami:pending", "tool:t1:whoami:in_progress", "tool:t1::completed" }, _sink.Events.ToArray());
            Assert.Equal(new[] { "end_turn" }, _sink.Finished.ToArray());
        }

        [Fact]
        public async Task A_text_that_did_not_come_in_pieces_is_shown_too()
        {
            await Create().SendAsync("whole");
            Assert.Equal("said at once", _sink.AllText);
        }

        [Fact]
        public async Task Several_messages_go_to_the_same_program()
        {
            var session = Create();
            await session.SendAsync("env NIC_BRIDGE_SECRET");
            var first = _sink.AllText;
            await session.SendAsync("env NIC_BRIDGE_SECRET");
            Assert.Equal(first + first, _sink.AllText);
            Assert.Equal(2, _sink.Finished.Count);
        }

        [Fact]
        public async Task The_bridge_values_are_in_the_environment_and_the_secret_ends_with_the_program()
        {
            var session = Create();
            await session.SendAsync("env NIC_BRIDGE_SECRET");
            var secret = _sink.AllText.Substring("NIC_BRIDGE_SECRET=".Length);
            Assert.True(_secrets.Validate(secret));

            session.Dispose();
            Assert.False(_secrets.Validate(secret));
        }

        [Fact]
        public async Task A_stop_during_the_start_does_not_leave_the_program_running()
        {
            ClaudeAgentConnection connection = null;
            var id = 0;
            connection = new ClaudeAgentConnection(Launch(), new AcpConnectionOptions { PipeName = "claude-test-pipe", ToolServerName = "pilot", Secrets = _secrets, WorkingDirectory = Path.GetTempPath() }, _sink, (kind, data) =>
            {
                if (kind == "engine-start")
                    connection.Dispose(); // the window was closed at this very moment
                else if (kind == "engine-process")
                    id = (int)JObject.FromObject(data)["Id"];
            });

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => connection.StartAsync(CancellationToken.None));
            Assert.False(connection.IsStarted);
            Assert.NotEqual(0, id);
            // The process itself is looked at: its Exited event may not come any more once the object is disposed.
            for (var i = 0; i < 100 && IsRunning(id); i++)
                await Task.Delay(100);
            Assert.False(IsRunning(id));
        }

        private static bool IsRunning(int id)
        {
            try
            {
                using (var process = System.Diagnostics.Process.GetProcessById(id))
                    return !process.HasExited;
            }
            catch (ArgumentException)
            {
                return false; // there is no such process
            }
        }

        [Fact]
        public async Task Images_and_a_leading_slash_reach_the_program_as_a_message()
        {
            var session = Create();
            await session.SendPromptAsync(new ChatPrompt("parts x", new[] { new ChatAttachment("scan.png", "page text", new ToolImage("image/png", new byte[] { 1, 2, 3 })) }));
            var parts = JArray.Parse(_sink.AllText);
            Assert.Equal(2, parts.Count);
            Assert.Contains("page text", (string)parts[0]["text"]);
            Assert.Equal("base64", (string)parts[1]["source"]["type"]);
            Assert.Equal("image/png", (string)parts[1]["source"]["media_type"]);
            Assert.Equal("AQID", (string)parts[1]["source"]["data"]);

            Assert.Equal("\n/compact", (string)ClaudeTexts.Content("/compact", null)[0]["text"]);
            Assert.Equal("a /compact", (string)ClaudeTexts.Content("a /compact", null)[0]["text"]);
        }

        [Theory]
        [InlineData(false, "ask", null, "allow")] // the application asks with its own card
        [InlineData(true, "read", null, "allow")] // reading is not asked about
        [InlineData(true, "ask", "allow", "allow")]
        [InlineData(true, "ask", "reject", "deny")]
        [InlineData(true, "ask", null, "deny")] // the card was closed
        [InlineData(false, "foreign", null, "deny")] // a tool of its own: must not exist here at all
        [InlineData(true, "foreign", "allow", "deny")]
        public async Task Permission_questions_are_answered(bool askAgent, string word, string answer, string expected)
        {
            _sink.PermissionAnswer = r => answer;
            await Create(askAgent).SendAsync(word);

            var decision = JObject.Parse(_sink.AllText);
            Assert.Equal(expected, (string)decision["behavior"]);
            var asked = askAgent && word == "ask";
            Assert.Equal(asked ? 1 : 0, _sink.PermissionRequests.Count);
            if (asked)
                Assert.Equal("delete_walls", _sink.PermissionRequests[0].Title);
            if (expected == "allow")
                Assert.Equal("x", (string)decision["updatedInput"]["id"]); // the program runs the tool with what comes back
            Assert.Equal("tool:t2::" + (expected == "allow" ? "completed" : asked ? "declined" : "failed"), _sink.Events.Last());
        }

        [Fact]
        public async Task The_application_names_its_calls()
        {
            _describe = (tool, input) => tool == "whoami" ? "Who is it " + input.Count : null;
            var session = Create();
            await session.SendAsync("echo hello");
            Assert.Equal(new[] { "tool:t1:Who is it 0:pending", "tool:t1:Who is it 0:in_progress", "tool:t1::completed" }, _sink.Events.ToArray());

            await session.SendAsync("ask"); // no label for this one
            Assert.Contains("tool:t2:delete_walls:in_progress", _sink.Events);
            await session.SendAsync("foreign"); // not a tool of the application
            Assert.Contains("tool:t2:Bash:in_progress", _sink.Events);
        }

        [Fact]
        public async Task A_mistake_in_a_label_does_not_end_the_answer()
        {
            _describe = (tool, input) => throw new InvalidOperationException("no label");
            await Create().SendAsync("echo hello");
            Assert.Empty(_sink.Errors);
            Assert.Equal("echo: echo hello", _sink.AllText);
            Assert.Contains("tool:t1:whoami:in_progress", _sink.Events);
        }

        [Fact]
        public async Task A_change_declined_on_the_card_of_the_application_is_not_an_error()
        {
            _takeDeclined = id => id == "t2";
            await Create().SendAsync("ask");
            Assert.Equal("tool:t2::declined", _sink.Events.Last());
        }

        [Fact]
        public async Task A_failing_permission_card_refuses_the_call()
        {
            _sink.PermissionAnswer = r => throw new InvalidOperationException("no window");
            await Create(askAgent: true).SendAsync("ask");
            Assert.Equal("deny", (string)JObject.Parse(_sink.AllText)["behavior"]);
        }

        [Fact]
        public async Task Stop_interrupts_the_answer_and_the_program_goes_on()
        {
            var session = Create();
            var turn = session.SendAsync("slow");
            await WaitAsync(() => _sink.AllText == "working");
            session.CancelTurn();
            await turn;
            Assert.Empty(_sink.Errors);
            Assert.Equal(new[] { "cancelled" }, _sink.Finished.ToArray());

            await session.SendAsync("whole");
            Assert.Equal("workingsaid at once", _sink.AllText);
            Assert.Empty(_sink.Notices); // not restarted
        }

        [Fact]
        public async Task A_program_that_does_not_stop_is_ended_so_that_its_answer_does_not_land_in_the_next_one()
        {
            var connection = new ClaudeAgentConnection(Launch(), new AcpConnectionOptions { PipeName = "p", ToolServerName = "pilot", Secrets = _secrets }, _sink);
            using (connection)
            using (var stop = new CancellationTokenSource())
            {
                await connection.StartAsync(CancellationToken.None);
                Assert.True(connection.IsStarted);
                var turn = connection.PromptAsync("stubborn", stop.Token);
                connection.Cancel();
                stop.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => turn);
                Assert.False(connection.IsStarted);
            }
        }

        [Fact]
        public async Task A_failure_of_the_service_leaves_the_conversation_usable()
        {
            var session = Create();
            await session.SendAsync("overload");
            Assert.Contains("529 Overloaded", Assert.Single(_sink.Errors));
            Assert.Equal("", _sink.AllText); // not shown a second time as an answer
            Assert.Equal(ChatState.Ready, session.State);
            await session.SendAsync("whole");
            Assert.Equal("said at once", _sink.AllText);
        }

        [Fact]
        public async Task A_sign_in_that_ran_out_points_to_the_settings()
        {
            await Create().SendAsync("noauth");
            Assert.Contains("press Sign in", Assert.Single(_sink.Errors));
        }

        [Fact]
        public async Task A_signed_out_program_is_reported_before_the_first_message()
        {
            await Create(false, "--signed-out").SendAsync("echo hello");
            Assert.Contains("press Sign in", Assert.Single(_sink.Errors));
            Assert.Equal("", _sink.AllText);
        }

        [Fact]
        public async Task Unknown_lines_and_messages_are_passed_over()
        {
            await Create().SendAsync("garbage");
            Assert.Empty(_sink.Errors);
            Assert.Equal("still here", _sink.AllText);
        }

        [Fact]
        public async Task An_exit_during_the_answer_shows_the_last_lines()
        {
            await Create().SendAsync("die");
            Assert.Contains("fatal: out of memory", Assert.Single(_sink.Errors));
        }

        [Fact]
        public async Task A_missing_bridge_is_told_once()
        {
            var session = Create(false, "--no-tools");
            await session.SendAsync("whole");
            await session.SendAsync("whole");
            Assert.Contains("application's tools", Assert.Single(_sink.Notices));
        }

        [Fact]
        public async Task An_old_program_gets_the_advice_to_update()
        {
            await Create(false, "--too-old").SendAsync("echo");
            Assert.Contains("claude update", Assert.Single(_sink.Errors));
        }

        private static async Task WaitAsync(Func<bool> ready)
        {
            for (var i = 0; i < 300 && !ready(); i++)
                await Task.Delay(50);
            Assert.True(ready());
        }
    }

    [Collection("Loc")]
    public class ClaudeControlsTests : IDisposable
    {
        private readonly RecordingSink _sink = new RecordingSink();
        private readonly List<string> _log = new List<string>();
        private AcpModelChoice[] _remembered;
        private ClaudeAgentConnection _connection;
        private ChatSession _session;

        private ChatSession Create(string model = null, string effort = null, params string[] flags)
        {
            var options = new AcpConnectionOptions
            {
                PipeName = "claude-test-pipe",
                ToolServerName = "pilot",
                Secrets = new SessionSecrets(),
                WorkingDirectory = Path.GetTempPath(),
                ModelId = model,
                EffortId = effort,
                Known = new EngineState { HasLimits = true },
                RememberModels = models => _remembered = models,
            };
            _connection = new ClaudeAgentConnection(ClaudeSessionTests.Launch(flags), options, _sink, (kind, data) =>
            {
                lock (_log)
                    _log.Add(kind);
            });
            return _session = new ChatSession(_connection, _sink);
        }

        public void Dispose() => _session?.Dispose();

        private async Task<EngineState> WaitAsync(Func<EngineState, bool> condition)
        {
            for (var i = 0; i < 100 && !condition(_connection.State); i++)
                await Task.Delay(50);
            Assert.True(condition(_connection.State));
            return _connection.State;
        }

        [Fact]
        public async Task The_model_and_the_effort_change_in_the_same_conversation()
        {
            var session = Create();
            await session.SendAsync("choice");
            Assert.Equal("default/auto", _sink.AllText);

            Assert.True(await session.ChooseEngineModelAsync("opus", "max"));
            Assert.Equal("opus", _connection.State.ModelId);
            Assert.Equal("max", _connection.State.EffortId);
            await session.SendAsync("choice");
            Assert.Equal("default/autoopus/max", _sink.AllText);

            Assert.True(await session.ChooseEngineModelAsync("", ""));
            Assert.Equal("default", _connection.State.ModelId);
            Assert.Null(_connection.State.EffortId);
            await session.SendAsync("choice");
            Assert.EndsWith("maxdefault/auto", _sink.AllText);
            Assert.Empty(_sink.Notices); // no restart
            Assert.Empty(_sink.Errors);
        }

        [Fact]
        public async Task A_choice_survives_a_start_that_fails()
        {
            var session = Create(null, null, "--die-on-choice");
            Assert.True(await session.ChooseEngineModelAsync("opus", "low"));
            Assert.NotNull(await session.PrepareAsync());
            Assert.Equal("opus", _connection.State.ChosenModelId);
            Assert.Equal("low", _connection.State.EffortId);
            Assert.NotNull(await session.PrepareAsync()); // the model is told again, so the program ends again
        }

        [Fact]
        public async Task A_model_refused_at_the_start_does_not_take_the_effort_with_it()
        {
            var session = Create();
            Assert.True(await session.ChooseEngineModelAsync("gone", "low"));
            await session.SendAsync("choice");
            Assert.Equal("default/low", _sink.AllText);
            Assert.Contains("gone", Assert.Single(_sink.Notices));
            Assert.Equal("", _connection.State.ChosenModelId);
            Assert.Equal("low", _connection.State.EffortId);
        }

        [Fact]
        public async Task A_refused_effort_leaves_the_accepted_model_in_force()
        {
            var session = Create(null, null, "--refuse-effort");
            Assert.Null(await session.PrepareAsync());
            await Assert.ThrowsAsync<AgentException>(() => session.ChooseEngineModelAsync("opus", "low"));
            Assert.Equal("opus", _connection.State.ChosenModelId);
            Assert.Null(_connection.State.EffortId);
            await session.SendAsync("choice");
            Assert.Equal("opus/auto", _sink.AllText);
        }

        [Fact]
        public async Task A_choice_before_the_start_and_after_a_restart_reaches_the_program()
        {
            var session = Create();
            Assert.True(await session.ChooseEngineModelAsync("opus", "low"));
            Assert.False(_connection.IsStarted);
            await session.SendAsync("choice");
            Assert.Equal("opus/low", _sink.AllText);

            await session.SendAsync("die");
            await session.SendAsync("choice");
            Assert.Equal("opus/lowopus/low", _sink.AllText);
        }

        [Fact]
        public async Task A_level_the_model_does_not_have_is_not_sent()
        {
            var session = Create();
            await session.PrepareAsync();
            Assert.True(await session.ChooseEngineModelAsync("opus", "xhigh"));
            Assert.Null(_connection.State.EffortId);
        }

        [Fact]
        public async Task A_refused_model_leaves_the_earlier_one()
        {
            var session = Create();
            await session.PrepareAsync();
            await session.ChooseEngineModelAsync("opus", "high");
            var error = await Assert.ThrowsAsync<AgentException>(() => session.ChooseEngineModelAsync("gone", "high"));
            Assert.Contains("Unknown model: gone", error.Message);
            Assert.Equal("opus", _connection.State.ModelId);
            await session.SendAsync("choice");
            Assert.Equal("opus/high", _sink.AllText);
        }

        [Fact]
        public async Task An_older_program_needs_a_new_start_and_shows_no_limits()
        {
            var session = Create(null, null, "--no-controls");
            await session.PrepareAsync();
            Assert.False(await session.ChooseEngineModelAsync("opus", ""));
            await WaitAsync(s => !s.HasLimits);
            Assert.Empty(_sink.Errors);
        }

        [Fact]
        public async Task The_models_are_known_after_the_start()
        {
            await Create().PrepareAsync();
            var state = _connection.State;
            Assert.Equal("9.9.9", state.Version);
            Assert.Equal(new[] { "default", "opus" }, state.Models.Select(m => m.Id).ToArray());
            Assert.Equal("For complex work", state.Models[1].Description);
            Assert.Equal(new[] { "low", "medium", "high", "max" }, state.EffortsOf("opus").Select(e => e.Id).ToArray()); // without the level this chat cannot pass on
            Assert.Empty(state.EffortsOf(null));
            Assert.Equal(2, _remembered.Length);
            Assert.Empty(_sink.AllText);
        }

        [Fact]
        public async Task The_limits_come_after_the_start_and_with_an_answer()
        {
            var session = Create();
            Assert.Null(_connection.State.Limits);
            await session.PrepareAsync();
            var limits = (await WaitAsync(s => s.Limits != null)).Limits;
            Assert.Equal(new[] { "five_hour", "seven_day", "seven_day_fable" }, limits.Select(l => l.Id).ToArray());
            Assert.Equal(new[] { 11, 93.5, 80 }, limits.Select(l => l.UsedPercent).ToArray());
            Assert.Equal(new[] { EngineLimitLevel.Normal, EngineLimitLevel.Critical, EngineLimitLevel.Warning }, limits.Select(l => l.Level).ToArray());
            Assert.Equal(new DateTime(2030, 1, 1, 5, 0, 0, DateTimeKind.Utc), limits[0].ResetsAt);

            await _connection.RefreshLimitsAsync(CancellationToken.None); // too early to ask again
            Assert.Equal(11, _connection.State.Limits[0].UsedPercent);

            await session.SendAsync("limits");
            var merged = _connection.State.Limits;
            Assert.Equal(new[] { 85, 93.5, 80 }, merged.Select(l => l.UsedPercent).ToArray());
            Assert.Equal(EngineLimitLevel.Warning, merged[0].Level);
            Assert.Equal(new DateTime(2030, 1, 1, 5, 0, 0, DateTimeKind.Utc), merged[0].ResetsAt);
        }

        [Fact]
        public async Task A_program_that_cannot_be_prepared_tells_why_without_a_message_in_the_chat()
        {
            var session = Create(null, null, "--signed-out");
            Assert.Contains("sign in first", await session.PrepareAsync());
            Assert.Empty(_sink.Errors);
            Assert.False(_connection.IsStarted);
        }

        [Fact]
        public async Task A_key_has_no_limits()
        {
            await Create(null, null, "--api-key").PrepareAsync();
            Assert.Null((await WaitAsync(s => !s.HasLimits)).Limits);
        }

        [Theory]
        [InlineData("{}")]
        [InlineData("{\"unifiedWindows\":{}}")]
        [InlineData("{\"rateLimitType\":\"overage\",\"utilization\":0.5}")]
        [InlineData("{\"rateLimitType\":\"five_hour\",\"utilization\":\"much\"}")]
        public void News_without_a_known_limit_changes_nothing(string info)
        {
            var known = new[] { new EngineLimit { Id = "five_hour" } };
            Assert.Same(known, ClaudeLimits.Merge(known, JObject.Parse(info)));
        }
    }

    [Collection("Loc")]
    public class ClaudeProbeTests
    {
        private static Task<EngineProbeResult> Run(string message, params string[] flags) =>
            EngineProbe.RunAsync(ClaudeSessionTests.Launch(flags), Path.GetTempPath(), TimeSpan.FromSeconds(30), CancellationToken.None, message);

        [Fact]
        public async Task The_check_shows_the_account_and_the_models()
        {
            var result = await Run(EngineProbe.DefaultTestMessage);
            Assert.Equal(EngineProbeStatus.Ready, result.Status);
            Assert.Equal(new[] { "default", "opus" }, result.Models.Select(m => m.Id));
            Assert.Contains("user@example.com, Claude Max", result.Message);
            Assert.Contains("answered the test message", result.Message);
            Assert.Equal("9.9.9", result.AgentVersion);
        }

        [Fact]
        public async Task The_check_names_the_key_when_a_key_is_used() =>
            Assert.Contains("ANTHROPIC_API_KEY", (await Run(null, "--api-key")).Message);

        [Theory]
        [InlineData(null, "--signed-out", EngineProbeStatus.SignInRequired, "Press Sign in")]
        [InlineData("noauth", null, EngineProbeStatus.SignInRequired, "Not logged in")]
        [InlineData("overload", null, EngineProbeStatus.Failed, "529")]
        [InlineData("die", null, EngineProbeStatus.Failed, "out of memory")]
        [InlineData(null, "--too-old", EngineProbeStatus.Failed, "claude update")]
        public async Task The_check_tells_what_is_wrong(string message, string flag, EngineProbeStatus status, string text)
        {
            var result = await Run(message, flag == null ? new string[0] : new[] { flag });
            Assert.Equal(status, result.Status);
            Assert.Contains(text, result.Message);
        }

        [Fact]
        public async Task A_silent_program_runs_into_the_time_limit()
        {
            var result = await EngineProbe.RunAsync(ClaudeSessionTests.Launch(), Path.GetTempPath(), TimeSpan.FromSeconds(4), CancellationToken.None, "stubborn");
            Assert.Equal(EngineProbeStatus.Failed, result.Status);
            Assert.Contains("4 seconds", result.Message);
        }
    }

    [Collection("Loc")]
    public class ClaudeProfileTests
    {
        private static EngineBuildContext Context(TempDirectory dir, string program = "C:\\tools\\claude.exe", Action<ChatSettings> change = null, string bridge = "C:\\bridge\\nic-bridge.exe")
        {
            var settings = new ChatSettings { EngineId = "claude-code" };
            change?.Invoke(settings);
            return new EngineBuildContext
            {
                Settings = settings,
                Paths = new ChatPaths(dir.Path),
                Profile = new ChatProfile { ToolServerName = "pilot" },
                BridgePath = bridge,
                Locate = (id, path) => id == "npx" ? "C:\\node\\npx.cmd" : program,
            };
        }

        private static string After(EngineLaunch launch, string option) => launch.Arguments[Array.IndexOf(launch.Arguments, option) + 1];

        [Fact]
        public void The_program_starts_without_its_own_tools_settings_and_extensions()
        {
            using (var dir = new TempDirectory())
            {
                var launch = EngineProfiles.Build(Context(dir));

                Assert.Equal(EngineProtocol.ClaudeStream, launch.Protocol);
                Assert.Equal("C:\\tools\\claude.exe", launch.FileName);
                foreach (var option in new[] { "--restricted", "--tools=", "--setting-sources=", "--strict-mcp-config", "--disable-slash-commands", "--no-chrome", "--no-session-persistence" })
                    Assert.Contains(option, launch.Arguments);
                Assert.Equal("stdio", After(launch, "--permission-prompt-tool"));
                Assert.Equal("manual", After(launch, "--permission-mode"));
                Assert.DoesNotContain("--model", launch.Arguments);
                Assert.DoesNotContain("--bare", launch.Arguments); // it would ignore the account the user signed in with
                Assert.True(File.Exists(After(launch, "--system-prompt-file")));
                Assert.False(launch.NodeBased);
                Assert.Equal(new[] { "auth", "login" }, launch.ConsoleSignIn.Arguments);
                Assert.Equal(launch.FileName, launch.ConsoleSignIn.FileName);
            }
        }

        [Fact]
        public void Through_npx_the_certificates_of_Windows_are_trusted()
        {
            using (var dir = new TempDirectory())
            {
                var native = EngineProfiles.Build(Context(dir));
                Assert.False(native.Environment.ContainsKey(NodeTrust.SystemCaVariable));

                var launch = EngineProfiles.Build(Context(dir, program: null, change: s => s.AllowPackageRunners = true)); // npx is Node.js and downloads the program
                Assert.Equal("C:\\node\\npx.cmd", launch.FileName);
                Assert.True(launch.NodeBased);
                Assert.Equal("1", launch.Environment[NodeTrust.SystemCaVariable]);
            }
        }

        [Fact]
        public void The_tools_file_holds_the_bridge_but_not_the_secret()
        {
            using (var dir = new TempDirectory())
            {
                var file = After(EngineProfiles.Build(Context(dir)), "--mcp-config");
                var server = JObject.Parse(File.ReadAllText(file))["mcpServers"]["pilot"];
                Assert.Equal("C:\\bridge\\nic-bridge.exe", (string)server["command"]);
                Assert.Equal("${NIC_BRIDGE_PIPE}", (string)server["env"]["NIC_BRIDGE_PIPE"]);
                Assert.Equal("${NIC_BRIDGE_SECRET}", (string)server["env"]["NIC_BRIDGE_SECRET"]);
            }
        }

        [Fact]
        public void The_check_of_the_settings_gets_no_tools()
        {
            using (var dir = new TempDirectory())
                Assert.DoesNotContain("--mcp-config", EngineProfiles.Build(Context(dir, bridge: null)).Arguments);
        }

        [Fact]
        public void Files_of_two_applications_do_not_replace_each_other()
        {
            using (var dir = new TempDirectory())
            {
                var first = After(EngineProfiles.Build(Context(dir)), "--mcp-config");
                var second = After(EngineProfiles.Build(Context(dir, bridge: "D:\\other\\nic-bridge.exe")), "--mcp-config");
                Assert.NotEqual(first, second);
                Assert.Contains("C:", File.ReadAllText(first));

                File.WriteAllText(first, "damaged");
                Assert.Equal(first, After(EngineProfiles.Build(Context(dir)), "--mcp-config"));
                Assert.Contains("mcpServers", File.ReadAllText(first));
            }
        }

        [Fact]
        public void Model_extra_arguments_and_variables_of_the_user_are_passed_on()
        {
            using (var dir = new TempDirectory())
            {
                var launch = EngineProfiles.Build(Context(dir, change: s =>
                {
                    s.ModelId = " opus ";
                    s.ExtraArguments = "--effort high";
                    s.Environment = new List<EnvVarSetting> { new EnvVarSetting { Name = "ENABLE_TOOL_SEARCH", Value = "auto" } };
                }));
                Assert.Equal("opus", After(launch, "--model"));
                Assert.Equal(new[] { "--effort", "high" }, launch.Arguments.Skip(launch.Arguments.Length - 2));
                Assert.Equal("auto", launch.Environment["ENABLE_TOOL_SEARCH"]);
                Assert.True(launch.Environment.ContainsKey("CLAUDECODE"));
                Assert.Null(launch.Environment["CLAUDECODE"]);
            }
        }

        [Theory]
        [InlineData("max", "max")]
        [InlineData(" ", null)]
        [InlineData("turbo", null)] // the program would not start with it
        public void The_effort_is_passed_on(string effort, string expected)
        {
            using (var dir = new TempDirectory())
            {
                var launch = EngineProfiles.Build(Context(dir, change: s => s.EffortId = effort));
                Assert.Equal(expected != null, launch.Arguments.Contains("--effort"));
                if (expected != null)
                    Assert.Equal(expected, After(launch, "--effort"));
            }
        }

        [Fact]
        public void Through_npx_the_package_comes_first()
        {
            using (var dir = new TempDirectory())
            {
                var launch = EngineProfiles.Build(Context(dir, program: null, change: s => s.AllowPackageRunners = true));
                Assert.Equal("C:\\node\\npx.cmd", launch.FileName);
                Assert.Equal(new[] { "-y", "@anthropic-ai/claude-code", "-p" }, launch.Arguments.Take(3));
                Assert.Single(launch.Arguments, "-y");
            }
        }

        [Fact]
        public void The_program_behind_the_npm_shim_is_started_directly()
        {
            using (var dir = new TempDirectory())
            {
                var shim = Path.Combine(dir.Path, "claude.cmd");
                File.WriteAllText(shim, "");
                Assert.Equal(shim, ClaudeProfile.NativeProgram(shim));

                var bin = Path.Combine(dir.Path, "node_modules", "@anthropic-ai", "claude-code", "bin");
                Directory.CreateDirectory(bin);
                var native = Path.Combine(bin, "claude.exe");
                File.WriteAllText(native, "");
                Assert.Equal(native, ClaudeProfile.NativeProgram(shim));
                Assert.Null(ClaudeProfile.NativeProgram(null));
            }
        }

        [Fact]
        public void Tool_names_carry_the_server()
        {
            Assert.Equal("mcp__pilot__", ClaudeProfile.ToolPrefix("pilot"));
            Assert.Equal("mcp__my_app__", ClaudeProfile.ToolPrefix("my app"));
        }

        [Theory]
        [InlineData("{\"tokenSource\":\"none\",\"apiProvider\":\"firstParty\"}", false)]
        [InlineData("{\"tokenSource\":\"none\",\"apiProvider\":\"bedrock\"}", true)]
        [InlineData("{\"tokenSource\":\"none\",\"apiKeySource\":\"ANTHROPIC_API_KEY\"}", true)]
        [InlineData("{\"tokenSource\":\"none\",\"apiKeySource\":\"none\"}", false)]
        [InlineData("{\"tokenSource\":\"claude.ai\"}", true)]
        [InlineData("{}", true)] // it does not say: the first message will tell
        [InlineData("5", true)]
        public void Only_a_clear_none_means_signed_out(string account, bool signedIn) =>
            Assert.Equal(signedIn, ClaudeInfo.Parse(new JObject { ["account"] = JToken.Parse(account) }).SignedIn);
    }
}
