using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Acp;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Rpc;
using Xunit;

namespace NetIntelligentChat.Core.Tests
{
    /// <summary>The model, the effort and the limits of an ACP engine against the fake engine of tests/NetIntelligentChat.FakeEngine.</summary>
    [Collection("Loc")]
    public class AcpControlsTests : IDisposable
    {
        private static readonly string FakeEngineDll = Path.Combine(AppContext.BaseDirectory, "fake-engine", "NetIntelligentChat.FakeEngine.dll");
        private readonly RecordingSink _sink = new RecordingSink();
        private readonly List<string> _log = new List<string>();
        private AcpModelChoice[] _remembered;
        private AcpAgentConnection _connection;
        private ChatSession _session;

        private ChatSession Create(string model = null, string effort = null, Action<EngineLaunch> launchChange = null, bool hasLimits = false, params string[] flags)
        {
            var launch = new EngineLaunch
            {
                DisplayName = "Fake",
                FileName = "dotnet",
                Arguments = new[] { FakeEngineDll }.Concat(flags).ToArray(),
            };
            launchChange?.Invoke(launch);
            var options = new AcpConnectionOptions
            {
                BridgePath = "C:\\bridge\\nic-bridge.exe",
                PipeName = "pilotchat-mcp-test",
                ToolServerName = "pilot",
                Secrets = new SessionSecrets(),
                WorkingDirectory = Path.GetTempPath(),
                ModelId = model,
                EffortId = effort,
                Known = new EngineState { HasLimits = hasLimits },
                RememberModels = models => _remembered = models,
            };
            _connection = new AcpAgentConnection(launch, options, _sink, (kind, data) =>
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

        private static string[] Ids(IEnumerable<EngineChoice> choices) => choices.Select(c => c.Id).ToArray();

        [Fact]
        public async Task The_models_and_the_efforts_are_known_after_the_start()
        {
            await Create(null, null, null, false, "--efforts").PrepareAsync();

            var state = _connection.State;
            Assert.Equal("0.0.1", state.Version);
            Assert.Equal(new[] { "m1", "m2" }, Ids(state.Models));
            Assert.All(state.Models, m => Assert.Null(m.Efforts)); // the engine tells the efforts only for the model in use
            Assert.Equal("m1", state.ModelId);
            Assert.Equal(new[] { "low", "medium", "high" }, Ids(state.Efforts));
            Assert.Equal(new[] { "m1", "m2" }, _remembered.Select(m => m.Id).ToArray());
            Assert.Null(state.EffortId); // the engine decides
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task The_model_and_the_effort_change_in_the_same_conversation(bool modelAsOption)
        {
            var session = modelAsOption ? Create(null, null, null, false, "--efforts", "--config-options") : Create(null, null, null, false, "--efforts");
            await session.PrepareAsync();

            Assert.True(await session.ChooseEngineModelAsync("m2", "max"));
            Assert.Equal("m2", _connection.State.ModelId);
            Assert.Equal("max", _connection.State.EffortId);
            Assert.Equal(new[] { "low", "max" }, Ids(_connection.State.Efforts)); // the list follows the model
            await session.SendAsync("choice");
            Assert.Equal("m2/max", _sink.AllText);

            Assert.True(await session.ChooseEngineModelAsync("", ""));
            Assert.Equal("m1", _connection.State.ModelId);
            Assert.Null(_connection.State.EffortId);
            Assert.Equal(new[] { "low", "medium", "high" }, Ids(_connection.State.Efforts));
            await session.SendAsync("choice");
            Assert.EndsWith("m1/medium", _sink.AllText); // the engine's own effort of the first model
            Assert.Empty(_sink.Notices); // no restart
            Assert.Empty(_sink.Errors);
        }

        [Fact]
        public async Task The_effort_alone_changes_and_goes_back_to_the_engines_own()
        {
            var session = Create(null, null, null, false, "--efforts");
            await session.PrepareAsync();

            Assert.True(await session.ChooseEngineModelAsync("", "high"));
            Assert.Equal("high", _connection.State.EffortId);
            await session.SendAsync("choice");
            Assert.Equal("m1/high", _sink.AllText);

            Assert.True(await session.ChooseEngineModelAsync("", ""));
            Assert.Null(_connection.State.EffortId);
            await session.SendAsync("choice");
            Assert.EndsWith("m1/medium", _sink.AllText);
        }

        [Fact]
        public async Task An_effort_the_model_does_not_have_is_not_sent()
        {
            var session = Create(null, null, null, false, "--efforts");
            await session.PrepareAsync();

            Assert.True(await session.ChooseEngineModelAsync("m2", "medium"));
            Assert.Null(_connection.State.EffortId);
            await session.SendAsync("choice");
            Assert.Equal("m2/low", _sink.AllText);
            Assert.Empty(_sink.Errors);
        }

        [Fact]
        public async Task A_choice_before_the_start_and_after_a_restart_reaches_the_engine()
        {
            var session = Create(null, null, null, false, "--efforts");
            Assert.True(await session.ChooseEngineModelAsync("m1", "high"));
            Assert.False(_connection.IsStarted);
            Assert.Equal("m1", _connection.State.ModelId);
            await session.SendAsync("choice");
            Assert.Equal("m1/high", _sink.AllText);

            Assert.True(await session.ChooseEngineModelAsync("m2", "max")); // neither is what the engine has by itself
            await session.SendAsync("die");
            await session.SendAsync("choice");
            Assert.EndsWith("m2/max", _sink.AllText);
        }

        [Fact]
        public async Task The_choice_of_the_settings_is_applied_at_the_start()
        {
            var session = Create("m2", "max", null, false, "--efforts");
            await session.SendAsync("choice");
            Assert.Equal("m2/max", _sink.AllText);
            Assert.Empty(_sink.Notices);
        }

        [Fact]
        public async Task An_effort_the_engine_does_not_offer_is_said_at_the_start()
        {
            var session = Create(null, "turbo", null, false, "--efforts");
            await session.SendAsync("choice");
            Assert.Equal("m1/medium", _sink.AllText);
            Assert.Contains("turbo", Assert.Single(_sink.Notices));
            Assert.Null(_connection.State.EffortId);
        }

        [Fact]
        public async Task A_model_the_launch_sets_needs_a_new_start_but_the_effort_changes_live()
        {
            var session = Create("m1", null, launch => launch.ModelAppliedByConfig = true, false, "--efforts");
            Assert.False(await session.ChooseEngineModelAsync("m2", ""));
            Assert.True(await session.ChooseEngineModelAsync("m1", "high")); // before the start: kept

            await session.PrepareAsync();
            Assert.Equal("high", _connection.State.EffortId);
            Assert.False(await session.ChooseEngineModelAsync("m2", "high"));
            Assert.True(await session.ChooseEngineModelAsync("m1", "low"));
            await session.SendAsync("choice");
            Assert.Equal("m1/low", _sink.AllText);
        }

        [Theory]
        [InlineData("--no-models")]
        [InlineData("--no-set-model")]
        public async Task An_engine_that_cannot_change_the_model_needs_a_new_start(string flag)
        {
            var session = Create(null, null, null, false, flag);
            await session.PrepareAsync();
            Assert.False(await session.ChooseEngineModelAsync("m2", ""));
            Assert.Empty(_sink.Errors);
            Assert.True(await session.ChooseEngineModelAsync("", "")); // nothing to change
            Assert.Empty(_connection.State.Efforts);
        }

        [Fact]
        public async Task A_choice_survives_a_start_that_fails()
        {
            var session = Create(null, null, null, false, "--efforts", "--die-on-choice");
            Assert.True(await session.ChooseEngineModelAsync("m2", "max"));
            Assert.NotNull(await session.PrepareAsync());
            Assert.Equal("m2", _connection.State.ChosenModelId);
            Assert.Equal("max", _connection.State.EffortId);
        }

        [Fact]
        public async Task A_refused_effort_leaves_the_accepted_model_in_force()
        {
            var session = Create(null, null, null, false, "--efforts", "--refuse-effort");
            Assert.Null(await session.PrepareAsync());
            await Assert.ThrowsAsync<AgentException>(() => session.ChooseEngineModelAsync("m2", "max"));
            Assert.Equal("m2", _connection.State.ChosenModelId);
            Assert.Null(_connection.State.EffortId);
        }

        [Fact]
        public async Task Opening_a_list_starts_no_sign_in_but_a_message_does()
        {
            var session = Create(null, null, null, false, "--auth", "agent");
            Assert.Contains("sign in first", await session.PrepareAsync());
            Assert.Empty(_sink.Notices);
            Assert.DoesNotContain("engine-auth", _log);

            await session.SendAsync("echo");
            Assert.Contains("engine-auth", _log);
            Assert.Empty(_sink.Errors);
        }

        [Fact]
        public async Task A_refused_model_leaves_the_earlier_one()
        {
            var session = Create(null, null, null, false, "--efforts");
            await session.PrepareAsync();
            Assert.True(await session.ChooseEngineModelAsync("m2", "max"));

            var error = await Assert.ThrowsAsync<AgentException>(() => session.ChooseEngineModelAsync("gone", "low"));
            Assert.Contains("Unknown model: gone", error.Message);
            Assert.Equal("m2", _connection.State.ModelId);
            Assert.Equal("max", _connection.State.EffortId);
            await session.SendAsync("choice");
            Assert.Equal("m2/max", _sink.AllText);
        }

        [Fact]
        public async Task The_engine_may_change_its_options_by_itself()
        {
            var session = Create(null, null, null, false, "--efforts");
            await session.PrepareAsync();
            Assert.DoesNotContain("ultra", Ids(_connection.State.Efforts));

            await session.SendAsync("push");

            Assert.Equal(new[] { "low", "medium", "high", "ultra" }, Ids(_connection.State.Efforts));
            Assert.True(await session.ChooseEngineModelAsync("", "ultra"));
            Assert.Equal("ultra", _connection.State.EffortId);
        }

        [Fact]
        public async Task Options_of_unexpected_types_are_taken_for_absent()
        {
            await Create(null, null, null, false, "--odd-options").PrepareAsync();

            Assert.Empty(_sink.Errors);
            var state = _connection.State;
            Assert.Empty(state.Models);
            Assert.Equal(new[] { "ok" }, Ids(state.Efforts));
            Assert.Null(state.ModelId);
        }

        [Fact]
        public async Task Models_that_do_not_work_as_the_model_setting_are_neither_offered_nor_remembered()
        {
            var session = Create(null, null, launch => launch.SessionModelIdsDiffer = true, false, "--efforts");
            await session.PrepareAsync();

            Assert.Empty(_connection.State.Models);
            Assert.Null(_connection.State.ModelId);
            Assert.Null(_remembered);
            Assert.Equal(new[] { "low", "medium", "high" }, Ids(_connection.State.Efforts));
        }

        // ---- limits ----

        [Fact]
        public async Task The_limits_come_after_the_start_and_are_not_asked_again_at_once()
        {
            var session = Create(null, null, null, false, "--quota");
            Assert.False(_connection.State.HasLimits);
            await session.PrepareAsync();

            var state = await WaitAsync(s => s.Limits != null);
            Assert.True(state.HasLimits);
            Assert.NotNull(state.LimitsAt);
            Assert.Equal(new[] { "5-hour limit", "Weekly limit" }, state.Limits.Select(l => l.Name).ToArray()); // one pool: its name is left out
            Assert.Equal(new[] { 41.0, 91.0 },state.Limits.Select(l => l.UsedPercent).ToArray());
            Assert.Equal(new[] { EngineLimitLevel.Normal, EngineLimitLevel.Critical }, state.Limits.Select(l => l.Level).ToArray());
            Assert.Equal(new DateTime(2030, 1, 1, 5, 0, 0, DateTimeKind.Utc), state.Limits[0].ResetsAt);
            Assert.Null(state.Limits[1].ResetsAt);

            await _connection.RefreshLimitsAsync(CancellationToken.None); // too early to ask again
            Assert.Equal(41, _connection.State.Limits[0].UsedPercent);
        }

        [Fact]
        public async Task A_notice_of_the_limits_replaces_them()
        {
            var session = Create(null, null, null, false, "--quota");
            await session.PrepareAsync();
            await WaitAsync(s => s.Limits != null);

            await session.SendAsync("quota");

            var limits = _connection.State.Limits;
            Assert.Equal(new[] { "Plan, 5-hour limit", "Plan, Weekly limit", "Extra usage, Monthly cap" }, limits.Select(l => l.Name).ToArray());
            Assert.Equal(25, limits[2].UsedPercent); // used 10 of 40
            Assert.Equal(3, limits.Select(l => l.Id).Distinct().Count());
        }

        [Fact]
        public async Task An_engine_without_the_quota_capability_has_no_limits()
        {
            var session = Create(null, null, null, true);
            Assert.True(_connection.State.HasLimits); // what was known before
            await session.PrepareAsync();

            var state = await WaitAsync(s => !s.HasLimits);
            Assert.Null(state.Limits);
            await _connection.RefreshLimitsAsync(CancellationToken.None);
            Assert.Null(_connection.State.Limits);
            Assert.Empty(_sink.Errors);
        }

        [Theory]
        [InlineData("{}")]
        [InlineData("{\"pools\":5}")]
        [InlineData("[]")]
        public void A_snapshot_that_is_none_has_no_limits(string snapshot) => Assert.Null(AcpQuota.Read(JToken.Parse(snapshot)));

        [Fact]
        public void A_meter_without_a_figure_or_with_wrong_types_is_left_out()
        {
            var limits = AcpQuota.Read(JObject.Parse(@"{ ""pools"": [ 3, { ""poolId"": ""p"", ""meters"": [
                { ""meterId"": ""a"", ""usedPercent"": ""much"" },
                { ""meterId"": ""b"", ""usedPercent"": 130, ""resetsAt"": ""soon"" },
                { ""meterId"": ""c"", ""used"": 1, ""limit"": 0 },
                ""x"" ] } ] }"));

            var limit = Assert.Single(limits);
            Assert.Equal("b", limit.Name);
            Assert.Equal(100, limit.UsedPercent);
            Assert.Equal(EngineLimitLevel.Critical, limit.Level);
            Assert.Null(limit.ResetsAt);
        }
    }
}
