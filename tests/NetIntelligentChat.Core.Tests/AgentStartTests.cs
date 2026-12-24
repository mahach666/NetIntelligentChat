using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NetIntelligentChat.Core.Acp;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Rpc;
using NetIntelligentChat.Core.Settings;
using Xunit;

namespace NetIntelligentChat.Core.Tests
{
    /// <summary>What live programs showed about the start: a sign-in takes longer than a start, a stub is not a program, the reason stands above the stack.</summary>
    public class AgentStartTests
    {
        private static readonly string FakeEngineDll = Path.Combine(AppContext.BaseDirectory, "fake-engine", "NetIntelligentChat.FakeEngine.dll");

        private static AcpAgentConnection Engine(IChatSink sink, params string[] arguments) => new AcpAgentConnection(
            new EngineLaunch { DisplayName = "Fake", FileName = "dotnet", Arguments = new[] { FakeEngineDll }.Concat(arguments).ToArray(), WorkingDirectory = Path.GetTempPath() },
            new AcpConnectionOptions { BridgePath = "C:\\unused\\nic-bridge.exe", PipeName = "unused", Secrets = new SessionSecrets(), WorkingDirectory = Path.GetTempPath() },
            sink);

        /// <summary>An agent whose start is written in the test.</summary>
        private sealed class ScriptedStart : IAgentConnection, IWaitsForUser
        {
            private readonly Func<ScriptedStart, CancellationToken, Task> _start;

            public ScriptedStart(Func<ScriptedStart, CancellationToken, Task> start) => _start = start;

            private Action<bool> _waiting;

            public event Action<bool> WaitingForUser
            {
                add => _waiting += value;
                remove
                {
                    _waiting -= value;
                    Unsubscribed?.Invoke();
                }
            }

            /// <summary>The start is over, the session has not looked at its result yet.</summary>
            public Action Unsubscribed { get; set; }

            public void Waiting(bool waiting) => _waiting?.Invoke(waiting);

            public bool Listened => _waiting != null;

            public string DisplayName => "Scripted";
            public bool IsStarted { get; private set; }
            public int Prompts { get; private set; }

            public async Task StartAsync(CancellationToken cancellation)
            {
                await _start(this, cancellation);
                IsStarted = true;
            }

            public Task<string> PromptAsync(string text, CancellationToken cancellation)
            {
                Prompts++;
                return Task.FromResult("end_turn");
            }

            public void Cancel() { }
            public void Stop() => IsStarted = false;
            public string Diagnostics() => "";
            public void Dispose() { }
        }

        // ---- the time of a sign-in ----

        [Fact]
        public async Task The_time_the_user_needs_for_a_sign_in_does_not_count_as_a_start_that_hangs()
        {
            var sink = new RecordingSink();
            var agent = new ScriptedStart(async (a, cancellation) =>
            {
                a.Waiting(true);
                await Task.Delay(1500, cancellation); // three times the limit
                a.Waiting(false);
            });
            using (var session = new ChatSession(agent, sink, null, TimeSpan.FromMilliseconds(500)))
            {
                await session.SendAsync("hello");

                Assert.Empty(sink.Errors);
                Assert.Equal(1, agent.Prompts);
                Assert.Equal(ChatState.Ready, session.State);
                Assert.False(agent.Listened);
            }
        }

        [Fact]
        public async Task After_the_sign_in_the_limit_of_the_start_runs_again()
        {
            var sink = new RecordingSink();
            var agent = new ScriptedStart(async (a, cancellation) =>
            {
                a.Waiting(true);
                a.Waiting(false);
                await Task.Delay(Timeout.Infinite, cancellation);
            });
            using (var session = new ChatSession(agent, sink, null, TimeSpan.FromMilliseconds(300)))
            {
                await session.SendAsync("hello").WaitAsync(TimeSpan.FromSeconds(15));

                Assert.Contains("did not answer", Assert.Single(sink.Errors));
                Assert.Equal(ChatState.Failed, session.State);
            }
        }

        [Fact]
        public async Task An_engine_tells_when_its_sign_in_begins_and_ends()
        {
            using (var connection = Engine(new RecordingSink(), "--auth", "agent"))
            {
                var waits = new System.Collections.Concurrent.ConcurrentQueue<bool>();
                connection.WaitingForUser += waits.Enqueue;

                await connection.StartAsync(CancellationToken.None);

                Assert.Equal(new[] { true, false }, waits.ToArray());
            }
        }

        // ---- Stop during the start ----

        [Fact]
        public async Task Stop_ends_a_sign_in_nobody_finishes()
        {
            var sink = new RecordingSink();
            using (var session = new ChatSession(Engine(sink, "--auth", "agent", "--hang-login"), sink))
            {
                var send = session.SendAsync("hello");
                Assert.True(Wait.Until(() => sink.Notices.Any(n => n.Contains("Signing in to Fake")), 30000));

                session.CancelTurn();
                await send.WaitAsync(TimeSpan.FromSeconds(15));

                Assert.Empty(sink.Errors);
                Assert.Equal(new[] { "cancelled" }, sink.Finished.ToArray());
                Assert.Equal(ChatState.Idle, session.State);
            }
        }

        [Fact]
        public async Task A_stopped_start_sends_nothing_and_the_next_message_starts_again()
        {
            var sink = new RecordingSink();
            var starts = 0;
            var agent = new ScriptedStart((a, cancellation) => ++starts == 1 ? Task.Delay(Timeout.Infinite, cancellation) : Task.CompletedTask);
            using (var session = new ChatSession(agent, sink))
            {
                var send = session.SendAsync("one");
                Assert.True(Wait.Until(() => starts == 1));
                session.CancelTurn();
                await send.WaitAsync(TimeSpan.FromSeconds(15));
                Assert.Equal(0, agent.Prompts);

                await session.SendAsync("two");

                Assert.Equal(1, agent.Prompts);
                Assert.Empty(sink.Errors);
                Assert.Equal(ChatState.Ready, session.State);
            }
        }

        [Fact]
        public async Task Stop_counts_even_when_the_agent_finishes_its_start_anyway()
        {
            var sink = new RecordingSink();
            var release = new TaskCompletionSource<bool>();
            var starts = 0;
            var agent = new ScriptedStart((a, cancellation) => // does not look at the cancellation
            {
                starts++;
                return release.Task;
            });
            using (var session = new ChatSession(agent, sink))
            {
                var send = session.SendAsync("one");
                Assert.True(Wait.Until(() => starts == 1));
                session.CancelTurn();
                release.SetResult(true);
                await send.WaitAsync(TimeSpan.FromSeconds(15));

                Assert.Equal(0, agent.Prompts);
                Assert.False(agent.IsStarted);
                Assert.Equal(ChatState.Idle, session.State);
            }
        }

        [Fact]
        public async Task A_second_Stop_at_the_end_of_the_start_changes_nothing()
        {
            var sink = new RecordingSink();
            var starts = 0;
            var agent = new ScriptedStart((a, cancellation) =>
            {
                starts++;
                return Task.Delay(Timeout.Infinite, cancellation);
            });
            using (var session = new ChatSession(agent, sink))
            {
                agent.Unsubscribed = session.CancelTurn;
                var send = session.SendAsync("one");
                Assert.True(Wait.Until(() => starts == 1));
                session.CancelTurn();
                await send.WaitAsync(TimeSpan.FromSeconds(15));

                Assert.Empty(sink.Errors);
                Assert.Equal(new[] { "cancelled" }, sink.Finished.ToArray());
                Assert.Equal(ChatState.Idle, session.State);
            }
        }

        // ---- the launcher of VS Code is not Copilot ----

        [Fact]
        public void The_Copilot_launcher_of_VS_Code_is_not_the_program()
        {
            using (var dir = new TempDirectory())
            {
                var launcher = Path.Combine(dir.Path, "Microsoft VS Code", "bin", "copilot-shim");
                var real = Path.Combine(dir.Path, "npm");
                Directory.CreateDirectory(launcher);
                Directory.CreateDirectory(real);
                File.WriteAllText(Path.Combine(launcher, "copilot.exe"), "");
                File.WriteAllText(Path.Combine(launcher, "copilot"), "");
                var copilot = CliCatalog.Find(CliCatalog.BuiltIn, "copilot");

                foreach (var folder in new[] { launcher, launcher + Path.DirectorySeparatorChar, launcher.ToUpperInvariant() })
                {
                    Assert.Equal(EnginePresence.Missing, EngineInventory.Look(CliCatalog.BuiltIn, new ChatSettings(), folder, null)["copilot"]);
                    Assert.Equal(CliAvailability.Missing, CliLauncher.Resolve(copilot, new ChatSettings(), folder, null).Availability);
                }

                // the program itself is found behind the launcher, which usually comes earlier in PATH
                File.WriteAllText(Path.Combine(real, "copilot.cmd"), "");
                var path = launcher + Path.PathSeparator + real;
                Assert.Equal(EnginePresence.Installed, EngineInventory.Look(CliCatalog.BuiltIn, new ChatSettings(), path, null)["copilot"]);
                Assert.Equal(Path.Combine(real, "copilot.cmd"), CliLauncher.Resolve(copilot, new ChatSettings(), path, null).FileName);

                // a path the user typed is used as it is
                var typed = new ChatSettings { ExecutablePath = Path.Combine(launcher, "copilot.exe") };
                Assert.Equal(typed.ExecutablePath, CliLauncher.Resolve(copilot, typed, path, null).FileName);
            }
        }

        // ---- the reason of a crash ----

        [Fact]
        public async Task The_reason_of_a_crash_is_shown_and_not_only_the_stack()
        {
            using (var connection = Engine(new RecordingSink(), "--crash-with-stack"))
            {
                var error = await Assert.ThrowsAsync<AgentException>(() => connection.StartAsync(CancellationToken.None));

                Assert.Contains("TypeError: Cannot read properties of undefined (reading 'model')", error.Message);
                Assert.DoesNotContain("resolveModelConfig", error.Message);
            }

            var check = await EngineProbe.RunAsync(
                new EngineLaunch { DisplayName = "Fake", FileName = "dotnet", Arguments = new[] { FakeEngineDll, "--crash-with-stack" }, WorkingDirectory = Path.GetTempPath() },
                Path.GetTempPath(), TimeSpan.FromSeconds(30), CancellationToken.None);
            Assert.Contains("TypeError: Cannot read properties of undefined (reading 'model')", check.Message);
        }

        [Theory]
        [InlineData("a\nb\nc\nd", "b\nc\nd")] // the last lines
        [InlineData("a\r\n\r\nb\r\n", "a\nb")] // empty lines do not count
        [InlineData("TypeError: x\n    at f (file:///C:/a.js:5:9)\n    at async main (file:///C:/a.js:1:2)\n    at file:///C:/a.js:3:4\n    at new Promise (<anonymous>)", "TypeError: x")]
        [InlineData("Error: x\n    at f (C:\\a.js:5:9) {\n  code: 'E1'\n}", "Error: x\n  code: 'E1'\n}")]
        [InlineData("System.Exception: x\n   at A.B() in C:\\a.cs:line 5\n   at A.C()", "System.Exception: x")]
        [InlineData("choose a model\n   at least one is needed", "choose a model\n   at least one is needed")] // a sentence, not a frame
        [InlineData("    at f (a.js:1:2)\n    at g (a.js:3:4)", "    at f (a.js:1:2)\n    at g (a.js:3:4)")] // nothing else was printed
        [InlineData("", "")]
        [InlineData(null, "")]
        public void The_last_lines_leave_out_the_stack(string output, string expected) => Assert.Equal(expected, EngineProcess.LastLines(output, 3));
    }
}
