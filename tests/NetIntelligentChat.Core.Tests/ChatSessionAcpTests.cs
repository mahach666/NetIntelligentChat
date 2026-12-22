using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Acp;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Rpc;
using Xunit;

namespace NetIntelligentChat.Core.Tests
{
    /// <summary>The chat session against a real process: the fake ACP engine from tests/NetIntelligentChat.FakeEngine.</summary>
    public class ChatSessionAcpTests : IDisposable
    {
        private static readonly string FakeEngineDll = Path.Combine(AppContext.BaseDirectory, "fake-engine", "NetIntelligentChat.FakeEngine.dll");
        private readonly SessionSecrets _secrets = new SessionSecrets();
        private readonly RecordingSink _sink = new RecordingSink();
        private ChatSession _session;

        private ChatSession Create(bool restricted = false, bool askAgent = false, bool systemPromptDelivered = false, string modelId = null,
            string[] engineArgs = null, string missingFile = null)
        {
            var launch = new EngineLaunch
            {
                DisplayName = "Fake",
                FileName = missingFile ?? "dotnet",
                Arguments = new[] { FakeEngineDll }.Concat(engineArgs ?? new string[0]).ToArray(),
                RestrictedByUs = restricted,
                SystemPromptDelivered = systemPromptDelivered,
                Environment = new System.Collections.Generic.Dictionary<string, string> { ["PIC_TEST_VALUE"] = "42", ["PILOT_PASSWORD"] = null },
            };
            var connection = new AcpAgentConnection(launch, new AcpConnectionOptions
            {
                BridgePath = "C:\\bridge\\nic-bridge.exe",
                PipeName = "pilotchat-mcp-test",
                ToolServerName = "pilot",
                Secrets = _secrets,
                SystemPrompt = "INSTRUCTION",
                ModelId = modelId,
                AskAgentPermissions = askAgent,
                WorkingDirectory = Path.GetTempPath(),
            }, _sink);
            _session = new ChatSession(connection, _sink);
            return _session;
        }

        public void Dispose() => _session?.Dispose();

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Images_require_the_ACP_capability(bool vision)
        {
            var session = Create(engineArgs: vision ? new[] { "--vision" } : null);
            await session.SendPromptAsync(new ChatPrompt("parts inspect", new[]
            {
                new ChatAttachment("scan.png", "page text", new ToolImage("image/png", new byte[] {1, 2, 3})),
            }));
            Assert.Empty(_sink.Errors);
            var parts = JArray.Parse(_sink.AllText);
            Assert.Equal(vision ? 2 : 1, parts.Count);
            Assert.Contains("page text", (string)parts[0]["text"]);
            if (vision)
            {
                Assert.Equal("image", (string)parts[1]["type"]);
                Assert.Equal("image/png", (string)parts[1]["mimeType"]);
                Assert.Equal("AQID", (string)parts[1]["data"]);
            }
        }

        [Fact]
        public async Task Message_roundtrip_streams_text_thoughts_and_tool_activity()
        {
            var session = Create();

            await session.SendAsync("echo hello");

            Assert.Empty(_sink.Errors);
            Assert.Contains("echo: echo hello", _sink.AllText);
            Assert.Equal("thinking", _sink.Thoughts.ToString());
            Assert.Contains("tool:t1:pilot: whoami:pending", _sink.Events);
            Assert.Contains("tool:t1::completed", _sink.Events);
            Assert.Equal(new[] { "end_turn" }, _sink.Finished.ToArray());
            Assert.Equal(ChatState.Ready, session.State);
            Assert.Equal(new[] { ChatState.Starting, ChatState.Ready, ChatState.Busy, ChatState.Ready }, _sink.States.ToArray());
        }

        [Fact]
        public async Task System_prompt_goes_with_first_message_only_when_engine_does_not_carry_it()
        {
            var session = Create(systemPromptDelivered: false);

            await session.SendAsync("echo one");
            await session.SendAsync("echo two");

            var text = _sink.AllText;
            Assert.Contains("one (with instructions)", text);
            Assert.Contains("two (without instructions)", text);
        }

        [Fact]
        public async Task System_prompt_is_not_prepended_when_engine_config_delivers_it()
        {
            var session = Create(systemPromptDelivered: true);

            await session.SendAsync("echo one");

            Assert.Contains("one (without instructions)", _sink.AllText);
        }

        [Fact]
        public async Task Bridge_gets_pipe_name_and_a_valid_secret_that_is_revoked_on_stop()
        {
            var session = Create();

            await session.SendAsync("mcp");

            var servers = JObject.Parse(_sink.AllText)["servers"][0];
            Assert.Equal("pilot", (string)servers["name"]);
            Assert.Equal("C:\\bridge\\nic-bridge.exe", (string)servers["command"]);
            var env = ((JArray)servers["env"]).ToDictionary(e => (string)e["name"], e => (string)e["value"]);
            Assert.Equal("pilotchat-mcp-test", env["NIC_BRIDGE_PIPE"]);
            Assert.True(_secrets.Validate(env["NIC_BRIDGE_SECRET"]));

            session.Dispose();

            Assert.False(_secrets.Validate(env["NIC_BRIDGE_SECRET"]));
            Assert.Equal(0, _secrets.Count);
        }

        [Fact]
        public async Task Environment_values_reach_engine_and_null_removes_inherited_ones()
        {
            Environment.SetEnvironmentVariable("PILOT_PASSWORD", "must-not-leak");
            try
            {
                var session = Create();

                await session.SendAsync("env PIC_TEST_VALUE");
                await session.SendAsync("env PILOT_PASSWORD");

                Assert.Contains("PIC_TEST_VALUE=42", _sink.AllText);
                Assert.Contains("PILOT_PASSWORD=<none>", _sink.AllText);
            }
            finally
            {
                Environment.SetEnvironmentVariable("PILOT_PASSWORD", null);
            }
        }

        [Fact]
        public async Task Restricted_engine_ordinary_tool_permission_is_allowed_automatically()
        {
            var session = Create(restricted: true);

            await session.SendAsync("ask");

            Assert.Empty(_sink.PermissionRequests);
            Assert.Contains("allowed: once", _sink.AllText);
        }

        [Fact]
        public async Task Restricted_engine_with_ask_setting_asks_the_user()
        {
            var session = Create(restricted: true, askAgent: true);
            _sink.PermissionAnswer = r => r.Options.First(o => o.IsAllow).OptionId;

            await session.SendAsync("ask");

            Assert.Single(_sink.PermissionRequests);
            Assert.Contains("allowed: once", _sink.AllText);
        }

        [Fact]
        public async Task Restricted_engine_file_access_request_is_never_auto_allowed()
        {
            var session = Create(restricted: true);
            _sink.PermissionAnswer = r => null; // the user closed the question

            await session.SendAsync("askfile");

            Assert.Single(_sink.PermissionRequests);
            Assert.Equal("edit", _sink.PermissionRequests[0].Kind);
            Assert.Contains("denied", _sink.AllText);
        }

        [Fact]
        public async Task Foreign_engine_always_asks_the_user_and_reject_is_passed_through()
        {
            var session = Create(restricted: false);
            _sink.PermissionAnswer = r => r.Options.First(o => !o.IsAllow).OptionId;

            await session.SendAsync("ask");

            Assert.Single(_sink.PermissionRequests);
            Assert.Contains("allowed: reject", _sink.AllText);
        }

        [Fact]
        public async Task Engine_dying_mid_turn_is_reported_with_stderr_and_next_message_restarts_it()
        {
            var session = Create();

            await session.SendAsync("die");

            Assert.Equal(ChatState.Failed, session.State);
            Assert.Contains(_sink.Errors, e => e.Contains("fatal: provider key missing"));

            await session.SendAsync("echo again");

            Assert.Contains("echo: echo again", _sink.AllText);
            Assert.Contains(_sink.Notices, n => n.Contains("was restarted"));
            Assert.Equal(ChatState.Ready, session.State);
        }

        [Fact]
        public async Task Missing_executable_is_reported_as_error_not_exception()
        {
            var session = Create(missingFile: Path.Combine(Path.GetTempPath(), "no-such-engine-" + Guid.NewGuid().ToString("N")));

            await session.SendAsync("echo hello");

            Assert.Equal(ChatState.Failed, session.State);
            Assert.Single(_sink.Errors);
            Assert.StartsWith("Could not start the engine", _sink.Errors[0]);
        }

        [Fact]
        public async Task Session_creation_error_is_reported()
        {
            var session = Create(engineArgs: new[] { "--fail-new-session" });

            await session.SendAsync("echo hello");

            Assert.Equal(ChatState.Failed, session.State);
            // -32000 / auth_required from session/new: the chat explains how to sign in instead of showing the raw code.
            Assert.Contains("Fake needs you to sign in first", _sink.Errors.Single());
        }

        [Fact]
        public async Task Model_is_selected_over_acp_when_engine_supports_it_and_notice_otherwise()
        {
            var ok = Create(modelId: "m2");
            await ok.SendAsync("echo hello");
            Assert.Empty(_sink.Notices);
            Assert.Empty(_sink.Errors);
            ok.Dispose();

            var sink2 = new RecordingSink();
            var launch = new EngineLaunch { DisplayName = "x", FileName = "dotnet", Arguments = new[] { FakeEngineDll, "--no-set-model" } };
            var connection = new AcpAgentConnection(launch, new AcpConnectionOptions { BridgePath = "b", PipeName = "p", Secrets = _secrets, ModelId = "m2", WorkingDirectory = Path.GetTempPath() }, sink2);
            using (var session = new ChatSession(connection, sink2))
            {
                await session.SendAsync("echo hello");
                Assert.Single(sink2.Notices);
                Assert.Contains("m2", sink2.Notices[0]);
                Assert.Contains("echo: echo hello", sink2.AllText);
            }
        }

        [Fact]
        public async Task Cancelling_a_long_answer_finishes_the_turn_with_cancelled()
        {
            var session = Create();
            var send = session.SendAsync("slow");
            Assert.True(Wait.Until(() => session.State == ChatState.Busy));

            session.CancelTurn();
            await send;

            Assert.Equal(new[] { "cancelled" }, _sink.Finished.ToArray());
            Assert.Equal(ChatState.Ready, session.State);
        }

        [Fact]
        public async Task Disposing_during_a_turn_does_not_hang_and_marks_stopped()
        {
            var session = Create();
            var send = session.SendAsync("slow");
            Assert.True(Wait.Until(() => session.State == ChatState.Busy));

            session.Dispose();

            var finished = await Task.WhenAny(send, Task.Delay(TimeSpan.FromSeconds(15)));
            Assert.Same(send, finished);
            Assert.Equal(ChatState.Stopped, session.State);
        }
    }
}
