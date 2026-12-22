using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NetIntelligentChat.Core.Agent;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.History;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Settings;
using NetIntelligentChat.Core.Tools;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace NetIntelligentChat.Core.Tests
{
    public class ComposerTests
    {
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task Files_reach_the_model_but_not_the_saved_history(bool rejectPictures)
        {
            var handler = new FakeHandler((i, r, b) => rejectPictures && b.Contains("image_url")
                ? FakeHandler.Json(HttpStatusCode.BadRequest, "{\"error\":{\"message\":\"Images unsupported\"}}")
                : FakeHandler.Sse(FakeHandler.TextDelta("ok", "stop")));
            var sink = new RecordingSink();
            var agent = new BuiltInAgentConnection(new HttpClient(handler),
                new BuiltInAgentSettings { BaseUrl = "https://provider.test/v1", ApiKey = "test" }, "test-model", "system",
                new ToolSet(new WriteModeSwitch(), new FakeConfirmations(), null), sink);
            using var session = new ChatSession(agent, sink);
            await session.SendPromptAsync(new ChatPrompt("question", new[]
            {
                new ChatAttachment("file.txt", "file-body"),
                new ChatAttachment("scan.pdf #1", "ocr-body", new ToolImage("image/png", new byte[] {1, 2, 3})),
            }));
            Assert.Empty(sink.Errors);
            Assert.Equal(rejectPictures ? 2 : 1, handler.Bodies.Count);
            Assert.Contains("data:image/png;base64,AQID", handler.Bodies.First());
            Assert.DoesNotContain("_attachment", handler.Bodies.First());
            Assert.Contains("question", handler.Bodies.Last());
            Assert.Contains("file-body", handler.Bodies.Last());
            Assert.Contains("ocr-body", handler.Bodies.Last());
            if (rejectPictures)
                Assert.DoesNotContain("image_url", handler.Bodies.Last());
            var saved = agent.ExportHistory().ToString();
            Assert.Contains("question", saved);
            Assert.Contains("file.txt", saved);
            Assert.DoesNotContain("file-body", saved);
            Assert.DoesNotContain("ocr-body", saved);
            Assert.DoesNotContain("base64", saved);
        }

        [Theory]
        [InlineData("OK\r\n[GOAL_DONE]  \n", "OK")]
        [InlineData("[GOAL_CONTINUE]", "")]
        [InlineData("Example [GOAL_DONE]", "Example [GOAL_DONE]")]
        [InlineData("[GOAL_DONE]\nMore text", "[GOAL_DONE]\nMore text")]
        public void Goal_protocol_is_hidden_only_at_the_end_of_a_goal_reply(string answer, string expected)
        {
            var record = new ChatRecord { Goal = new ChatGoal { Objective = "Test" } };
            var sink = new RecordingSink();
            var recorder = new ChatRecorder(sink, record, null);
            record.Goal.Resume();
            recorder.UserMessage("test");
            foreach (var ch in answer)
                recorder.AssistantText(ch.ToString());
            recorder.TurnFinished("end_turn");
            Assert.Equal(expected, record.Items.Last().Text);
            Assert.Equal(answer, sink.AllText);
            record.Goal.Pause();
            recorder.UserMessage("normal message");
            recorder.AssistantText(answer);
            recorder.TurnFinished("end_turn");
            Assert.Equal(answer, record.Items.Last().Text);
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        [InlineData(true, true)]
        public async Task Built_in_goal_instructions_do_not_leak_to_the_next_question(bool restore, bool rejectImages)
        {
            var handler = new FakeHandler((i, r, body) =>
            {
                if (rejectImages && body.Contains("image_url"))
                    return FakeHandler.Json(HttpStatusCode.BadRequest, "{\"error\":{\"message\":\"Images unsupported\"}}");
                return FakeHandler.Sse(FakeHandler.TextDelta(body.Contains("[GOAL_CONTINUE]") ? "Checked\n[GOAL_DONE]" : "Normal", "stop"));
            });
            var sink = new RecordingSink();
            using var http = new HttpClient(handler);
            using var agent = new BuiltInAgentConnection(http,
                new BuiltInAgentSettings { BaseUrl = "https://provider.test/v1", ApiKey = "test" }, "test-model", "system",
                new ToolSet(new WriteModeSwitch(), new FakeConfirmations(), null), sink);
            using var session = new ChatSession(agent, sink);
            var goal = new ChatGoal { Objective = "Check the drawing" };
            goal.Resume();
            var prompt = goal.NextTurn(new[]
            {
                new ChatAttachment("scan.pdf", "OCR number 6283", new ToolImage("image/png", new byte[] { 1, 2, 3 })),
            });
            Assert.Contains("[GOAL_CONTINUE]", prompt.TextOnly);
            await session.SendPromptAsync(prompt);
            Assert.Contains("[GOAL_DONE]", sink.AllText);
            Assert.All(handler.Bodies, body =>
            {
                Assert.Contains("OCR number 6283", body);
                Assert.Contains("[GOAL_CONTINUE]", body);
            });
            var history = agent.ExportHistory();
            Assert.DoesNotContain("[GOAL_", history.ToString());
            Assert.DoesNotContain("OCR number", history.ToString());
            if (restore)
                agent.RestoreHistory(history);
            await session.SendAsync("Another question");
            Assert.Empty(sink.Errors);
            var next = handler.Bodies.Last();
            Assert.DoesNotContain("[GOAL_", next);
            Assert.Contains("Check the drawing", next);
            Assert.Contains("Checked", next);
            Assert.Contains("Another question", next);
            Assert.Equal(!restore, next.Contains("OCR number 6283"));
        }

        [Fact]
        public void A_goal_is_bounded_and_inert_after_reopening()
        {
            var goal = new ChatGoal { Objective = "Review doors" };
            goal.Resume();
            for (var i = 1; i <= ChatGoal.Limit; i++)
            {
                Assert.Contains(goal.Objective, goal.NextPrompt());
                Assert.Equal(i < ChatGoal.Limit, goal.Finish("end_turn", "progress\n[GOAL_CONTINUE]"));
            }
            Assert.Throws<InvalidOperationException>(() => goal.NextPrompt());
            goal.Resume();
            var restored = JsonConvert.DeserializeObject<ChatRecord>(JsonConvert.SerializeObject(new ChatRecord { Goal = goal })).Goal;
            Assert.False(restored.Running);
            Assert.Equal(goal.Turns, restored.Turns);
            restored.Resume();
            restored.NextPrompt();
            Assert.False(restored.Finish("end_turn", "verified\n[GOAL_DONE]"));
            Assert.True(restored.Done);
        }

        [Theory]
        [InlineData("cancelled", "[GOAL_CONTINUE]")]
        [InlineData("max_tokens", "[GOAL_DONE]")]
        [InlineData("end_turn", "example [GOAL_CONTINUE]")]
        [InlineData("end_turn", "Need input")]
        public void Stops_on_incomplete_or_ambiguous_answers(string reason, string answer)
        {
            var goal = new ChatGoal { Objective = "Review doors" };
            goal.Resume();
            goal.NextPrompt();
            Assert.False(goal.Finish(reason, answer));
            Assert.False(goal.Done);
            goal.Resume();
            goal.Pause();
            Assert.False(goal.Finish("end_turn", "[GOAL_CONTINUE]"));
        }
    }
}
