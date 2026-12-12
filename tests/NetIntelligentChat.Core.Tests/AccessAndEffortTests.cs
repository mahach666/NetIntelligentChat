using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Agent;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Settings;
using NetIntelligentChat.Core.Tools;
using Xunit;

namespace NetIntelligentChat.Core.Tests
{
    /// <summary>Режимы доступа агента: «Только чтение», «С подтверждением», «Без подтверждений».</summary>
    public sealed class AccessModeTests
    {
        [Fact]
        public void Levels_map_to_the_write_mode_and_back()
        {
            var mode = new WriteModeSwitch();
            Assert.Equal(AccessLevel.ReadOnly, mode.Level);
            Assert.False(mode.AutoApprove);

            mode.Set(AccessLevel.Ask);
            Assert.Equal(WriteMode.ReadWrite, mode.Mode);
            Assert.Equal(AccessLevel.Ask, mode.Level);
            Assert.False(mode.AutoApprove);

            mode.Set(AccessLevel.Auto);
            Assert.Equal(WriteMode.ReadWrite, mode.Mode);
            Assert.Equal(AccessLevel.Auto, mode.Level);
            Assert.True(mode.AutoApprove);

            mode.Set(AccessLevel.ReadOnly);
            Assert.Equal(WriteMode.ReadOnly, mode.Mode);
            Assert.False(mode.AutoApprove);
        }

        [Fact]
        public void The_old_two_state_api_never_turns_confirmations_off()
        {
            var mode = new WriteModeSwitch();
            mode.Set(AccessLevel.Auto);
            mode.Set(WriteMode.ReadWrite); // хозяин со старым переключателем «чтение/запись»: запись с карточками
            Assert.Equal(AccessLevel.Ask, mode.Level);
            mode.Set(WriteMode.ReadOnly);
            Assert.Equal(AccessLevel.ReadOnly, mode.Level);
        }

        [Fact]
        public void Changed_fires_only_when_the_level_really_changes()
        {
            var mode = new WriteModeSwitch();
            var raised = 0;
            mode.Changed += (s, e) => raised++;
            mode.Set(AccessLevel.ReadOnly);
            Assert.Equal(0, raised);
            mode.Set(AccessLevel.Ask);
            mode.Set(AccessLevel.Ask);
            mode.Set(AccessLevel.Auto);
            mode.Set(AccessLevel.ReadOnly);
            Assert.Equal(3, raised);
        }

        [Fact]
        public async Task Writes_are_confirmed_by_a_card_unless_the_level_is_auto()
        {
            var cards = new FakeConfirmations();
            var mode = new WriteModeSwitch(WriteMode.ReadWrite);
            var request = new ConfirmationRequest { Title = "Записать", Lines = new[] { "строка" } };

            var asked = await mode.ConfirmWriteAsync(cards, request, TimeSpan.FromSeconds(5), CancellationToken.None);
            Assert.Equal(ConfirmationDecision.Approved, asked);
            Assert.Single(cards.Requests);

            cards.Decision = ConfirmationDecision.Rejected;
            Assert.Equal(ConfirmationDecision.Rejected, await mode.ConfirmWriteAsync(cards, request, TimeSpan.FromSeconds(5), CancellationToken.None));
            Assert.Equal(2, cards.Requests.Count);

            mode.Set(AccessLevel.Auto);
            var events = new List<string>();
            var auto = await mode.ConfirmWriteAsync(cards, request, TimeSpan.FromSeconds(5), CancellationToken.None, (name, data) => events.Add(name), "fs_write");
            Assert.Equal(ConfirmationDecision.Approved, auto);
            Assert.Equal(2, cards.Requests.Count); // новой карточки нет
            Assert.Equal(new[] { "write-auto-approved" }, events);
        }

        [Fact]
        public async Task The_file_write_tool_skips_its_card_in_auto_mode_but_not_in_ask_mode()
        {
            using (var dir = new TempDirectory())
            {
                var cards = new FakeConfirmations { Decision = ConfirmationDecision.Rejected };
                var mode = new WriteModeSwitch(WriteMode.ReadWrite);
                var tools = new FileTools(new FolderPolicy(new[] { new FolderGrant { Path = dir.Path, Write = true } }), mode, cards, 256);
                var path = Path.Combine(dir.Path, "a.txt");

                var refused = await tools.CallAsync("fs_write", JObject.FromObject(new { path, content = "один" }), CancellationToken.None);
                Assert.True(refused.IsError);
                Assert.False(File.Exists(path));
                Assert.Single(cards.Requests);

                mode.Set(AccessLevel.Auto);
                var done = await tools.CallAsync("fs_write", JObject.FromObject(new { path, content = "два" }), CancellationToken.None);
                Assert.False(done.IsError);
                Assert.Equal("два", File.ReadAllText(path));
                Assert.Single(cards.Requests); // карточек не прибавилось

                var edit = await tools.CallAsync("fs_edit", JObject.FromObject(new { path, old = "два", @new = "три" }), CancellationToken.None);
                Assert.False(edit.IsError);
                Assert.Equal("три", File.ReadAllText(path));
                Assert.Single(cards.Requests);
            }
        }

        [Fact]
        public async Task A_read_only_switch_still_refuses_writes_even_if_auto_was_set_before()
        {
            using (var dir = new TempDirectory())
            {
                var cards = new FakeConfirmations();
                var mode = new WriteModeSwitch(WriteMode.ReadWrite);
                mode.Set(AccessLevel.Auto);
                mode.Set(AccessLevel.ReadOnly);
                Assert.False(mode.AutoApprove);
                var tools = new FileTools(new FolderPolicy(new[] { new FolderGrant { Path = dir.Path, Write = true } }), mode, cards, 256);

                var result = await tools.CallAsync("fs_write", JObject.FromObject(new { path = Path.Combine(dir.Path, "b.txt"), content = "x" }), CancellationToken.None);

                Assert.True(result.IsError);
                Assert.Empty(cards.Requests);
                Assert.False(File.Exists(Path.Combine(dir.Path, "b.txt")));
            }
        }

        [Fact]
        public void The_model_is_told_when_writes_need_no_confirmation()
        {
            var write = new[] { new McpToolDefinition("update_object", "Меняет объект", null, false) };
            var normal = BuiltInAgentConnection.ModeNote(write);
            var auto = BuiltInAgentConnection.ModeNote(write, true);
            Assert.NotEqual(normal, auto);
            Assert.Contains("без подтверждений", auto);
            Assert.DoesNotContain("без подтверждений", normal);
            var readOnly = BuiltInAgentConnection.ModeNote(new McpToolDefinition[0], true);
            Assert.DoesNotContain("без подтверждений", readOnly); // нет инструментов записи: говорить не о чем
        }
    }

    /// <summary>Усилие рассуждения модели (reasoning effort): настройки, имя поля у провайдера, отправка, запасной путь при отказе.</summary>
    public sealed class ReasoningEffortTests
    {
        [Theory]
        [InlineData("low", "low")]
        [InlineData(" HIGH ", "high")]
        [InlineData("Medium", "medium")]
        [InlineData("xhigh", "xhigh")]
        [InlineData("max", "")]
        [InlineData("", "")]
        [InlineData(null, "")]
        public void Values_are_normalized(string value, string expected)
        {
            Assert.Equal(expected, ReasoningEffort.Normalize(value));
        }

        [Theory]
        [InlineData("gpt-5", true)]
        [InlineData("gpt-5-mini", true)]
        [InlineData("openai/gpt-5.1", true)]
        [InlineData("o3", true)]
        [InlineData("o4-mini", true)]
        [InlineData("openai/gpt-oss-120b", true)]
        [InlineData("gemini-2.5-pro", true)]
        [InlineData("grok-4", true)]
        [InlineData("gpt-4.1", false)]
        [InlineData("deepseek-chat", false)]
        [InlineData("claude-sonnet", false)]
        [InlineData("o", false)]
        [InlineData("o1x", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void Likely_reasoning_models_are_recognised_by_name(string model, bool expected)
        {
            Assert.Equal(expected, ReasoningEffort.Likely(model));
        }

        [Fact]
        public void The_request_depends_on_the_provider_and_is_empty_for_auto()
        {
            Assert.Null(ReasoningEffort.RequestFor("https://api.openai.com/v1", ""));
            Assert.Null(ReasoningEffort.RequestFor("https://api.openai.com/v1", "turbo"));

            var openai = ReasoningEffort.RequestFor("https://api.openai.com/v1", "high");
            Assert.False(openai.Nested);
            Assert.Equal("high", openai.Value);

            var router = ReasoningEffort.RequestFor("https://openrouter.ai/api/v1", "xhigh");
            Assert.True(router.Nested);
            Assert.Equal("xhigh", router.Value);

            var gemini = ReasoningEffort.RequestFor("https://generativelanguage.googleapis.com/v1beta/openai", "xhigh");
            Assert.False(gemini.Nested);
            Assert.Equal("high", gemini.Value); // Gemini знает low, medium, high
            Assert.Equal("low", ReasoningEffort.RequestFor("https://generativelanguage.googleapis.com/v1beta/openai", "low").Value);
        }

        [Fact]
        public void The_body_field_is_flat_for_openai_and_nested_for_openrouter()
        {
            var flat = new JObject();
            new EffortRequest(false, "low").ApplyTo(flat);
            Assert.Equal("low", (string)flat["reasoning_effort"]);
            Assert.Null(flat["reasoning"]);

            var nested = new JObject();
            new EffortRequest(true, "medium").ApplyTo(nested);
            Assert.Equal("medium", (string)nested["reasoning"]["effort"]);
            Assert.Null(nested["reasoning_effort"]);
        }

        [Fact]
        public async Task The_client_sends_the_effort_only_when_asked()
        {
            var handler = new FakeHandler((i, r, b) => FakeHandler.Sse(FakeHandler.TextDelta("ок", "stop")));
            var client = new OpenAiChatClient(new HttpClient(handler), new BuiltInAgentSettings { BaseUrl = "https://api.openai.com/v1", ApiKey = "k" });
            var messages = new List<JObject> { new JObject { ["role"] = "user", ["content"] = "привет" } };

            await client.CompleteAsync("gpt-5", messages, new List<JObject>(), null, null, CancellationToken.None);
            await client.CompleteAsync("gpt-5", messages, new List<JObject>(), null, null, CancellationToken.None, new EffortRequest(false, "high"));

            Assert.Null(JObject.Parse(handler.Bodies[0])["reasoning_effort"]);
            Assert.Equal("high", (string)JObject.Parse(handler.Bodies[1])["reasoning_effort"]);
        }

        private static (BuiltInAgentConnection Agent, RecordingSink Sink, FakeHandler Handler, List<string> Dropped, ToolSet Tools) Agent(
            Func<int, HttpRequestMessage, string, HttpResponseMessage> respond, string effort, string baseUrl = "https://api.openai.com/v1")
        {
            var handler = new FakeHandler(respond);
            var sink = new RecordingSink();
            var dropped = new List<string>();
            var tools = new ToolSet(new WriteModeSwitch(), new FakeConfirmations(), null);
            var agent = new BuiltInAgentConnection(new HttpClient(handler), new BuiltInAgentSettings { BaseUrl = baseUrl, ApiKey = "k" }, "gpt-5",
                "system", tools, sink, null, null, () => effort, null, () => dropped.Add("dropped"));
            return (agent, sink, handler, dropped, tools);
        }

        [Fact]
        public async Task The_agent_sends_the_chosen_effort_with_every_request()
        {
            var rig = Agent((i, r, b) => FakeHandler.Sse(FakeHandler.TextDelta("ок", "stop")), "medium");
            await rig.Agent.StartAsync(CancellationToken.None);

            await rig.Agent.PromptAsync("привет", CancellationToken.None);
            await rig.Agent.PromptAsync("ещё", CancellationToken.None);

            Assert.All(rig.Handler.Bodies, body => Assert.Equal("medium", (string)JObject.Parse(body)["reasoning_effort"]));
            Assert.Empty(rig.Dropped);
        }

        [Fact]
        public async Task The_agent_sends_no_effort_field_when_none_is_chosen()
        {
            var rig = Agent((i, r, b) => FakeHandler.Sse(FakeHandler.TextDelta("ок", "stop")), "");
            await rig.Agent.StartAsync(CancellationToken.None);

            await rig.Agent.PromptAsync("привет", CancellationToken.None);

            var body = JObject.Parse(rig.Handler.Bodies.Single());
            Assert.Null(body["reasoning_effort"]);
            Assert.Null(body["reasoning"]);
        }

        [Fact]
        public async Task A_provider_that_rejects_the_effort_gets_the_request_again_without_it_and_the_choice_is_dropped()
        {
            var rig = Agent((i, r, b) => JObject.Parse(b)["reasoning_effort"] != null
                ? FakeHandler.Json(HttpStatusCode.BadRequest, "{\"error\":{\"message\":\"Unsupported parameter: reasoning_effort\"}}")
                : FakeHandler.Sse(FakeHandler.TextDelta("ответ", "stop")), "high");
            await rig.Agent.StartAsync(CancellationToken.None);

            await rig.Agent.PromptAsync("привет", CancellationToken.None);
            await rig.Agent.PromptAsync("ещё", CancellationToken.None);

            Assert.Equal(3, rig.Handler.Bodies.Count); // отказ, повтор без поля, следующий вопрос уже без поля
            Assert.Null(JObject.Parse(rig.Handler.Bodies[1])["reasoning_effort"]);
            Assert.Null(JObject.Parse(rig.Handler.Bodies[2])["reasoning_effort"]);
            Assert.Single(rig.Dropped);
            Assert.Single(rig.Sink.Notices);
            Assert.Contains("Высокое", rig.Sink.Notices[0]);
            Assert.DoesNotContain("high", rig.Sink.Notices[0]);
            Assert.Equal("ответответ", rig.Sink.AllText);
        }

        [Fact]
        public async Task A_400_that_is_not_about_effort_is_not_retried_and_points_at_the_effort_setting()
        {
            var rig = Agent((i, r, b) => FakeHandler.Json(HttpStatusCode.BadRequest, "{\"error\":{\"message\":\"context length exceeded\"}}"), "high");
            await rig.Agent.StartAsync(CancellationToken.None);

            var ex = await Assert.ThrowsAsync<AgentException>(() => rig.Agent.PromptAsync("привет", CancellationToken.None));

            Assert.Single(rig.Handler.Bodies);
            Assert.Contains("context length exceeded", ex.Message);
            Assert.Contains("Высокое", ex.Message);
            Assert.Empty(rig.Dropped);
        }

        [Fact]
        public void Effort_choices_are_kept_per_provider_and_model()
        {
            var settings = new ChatSettings();
            settings.SetEffort("p1", "gpt-5", "high");
            settings.SetEffort("p1", "o3", "low");
            settings.SetEffort("p2", "gpt-5", "medium");

            Assert.Equal("high", settings.GetEffort("p1", "gpt-5"));
            Assert.Equal("low", settings.GetEffort("p1", "o3"));
            Assert.Equal("medium", settings.GetEffort("p2", "gpt-5"));
            Assert.Equal("", settings.GetEffort("p3", "gpt-5"));

            settings.SetEffort("p1", "gpt-5", "");
            Assert.Equal("", settings.GetEffort("p1", "gpt-5"));
            Assert.Equal("low", settings.Clone().GetEffort("p1", "o3")); // копия настроек (окно настроек) не теряет выбор
        }
    }
}
