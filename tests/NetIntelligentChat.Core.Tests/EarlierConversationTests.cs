using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Agent;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.History;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Settings;
using NetIntelligentChat.Core.Tools;
using Xunit;

namespace NetIntelligentChat.Core.Tests
{
    /// <summary>An agent that starts without a memory (a chat opened from the list, a program started anew) is told what was said before.</summary>
    public class EarlierConversationTests
    {
        /// <summary>An external program: it remembers what it was told until it is stopped.</summary>
        private sealed class Program : IAgentConnection
        {
            public List<string> Told { get; } = new List<string>();
            public Func<string, string> Answer { get; set; } = text => "end_turn";
            public string DisplayName => "Program";
            public bool IsStarted { get; private set; }

            public Task StartAsync(CancellationToken cancellation)
            {
                IsStarted = true;
                return Task.CompletedTask;
            }

            public Task<string> PromptAsync(string text, CancellationToken cancellation)
            {
                Told.Add(text);
                return Task.FromResult(Answer(text));
            }

            public void Cancel() { }
            public void Stop() => IsStarted = false;
            public string Diagnostics() => "";
            public void Dispose() => Stop();
        }

        private static TranscriptItem Item(TranscriptKind kind, string text, string status = null) => new TranscriptItem { Kind = kind, Text = text, Status = status };

        private static ChatRecord Saved() => new ChatRecord
        {
            Items =
            {
                Item(TranscriptKind.User, "Build the tower, 330 m"),
                Item(TranscriptKind.Thought, "private reasoning"),
                Item(TranscriptKind.Assistant, "The first platform stands at 57 m."),
                Item(TranscriptKind.Tool, "Create levels", "completed"),
                Item(TranscriptKind.Notice, "Signed in"),
            },
        };

        private static async Task Say(ChatSession session, ChatRecorder recorder, string text)
        {
            recorder.UserMessage(text);
            await session.SendAsync(text);
        }

        private static JArray Lines(string told)
        {
            var start = told.IndexOf("[{", StringComparison.Ordinal);
            return JArray.Parse(told.Substring(start, told.IndexOf("}]", start, StringComparison.Ordinal) + 2 - start));
        }

        [Fact]
        public async Task A_program_is_told_the_saved_chat_once_with_the_first_message()
        {
            var agent = new Program();
            var recorder = new ChatRecorder(new RecordingSink(), Saved(), null);
            using (var session = new ChatSession(agent, recorder) { Earlier = recorder.EarlierConversation })
            {
                await Say(session, recorder, "Go on");
                await Say(session, recorder, "And now the lift");

                Assert.Equal(2, agent.Told.Count);
                Assert.EndsWith("Go on", agent.Told[0]);
                Assert.Equal(new[] { "user", "assistant", "tool" }, Lines(agent.Told[0]).Select(l => (string)l["role"]));
                Assert.Contains("330 m", agent.Told[0]);
                Assert.Contains("57 m", agent.Told[0]);
                Assert.Contains("Create levels", agent.Told[0]);
                Assert.DoesNotContain("private reasoning", agent.Told[0]);
                Assert.Equal("And now the lift", agent.Told[1]);
                // The window and the history keep what the user typed.
                Assert.Equal("Go on", recorder.Record.Items.Last(i => i.Kind == TranscriptKind.User && i.Text != "And now the lift").Text);
            }
        }

        [Fact]
        public async Task A_new_chat_sends_only_the_message()
        {
            var agent = new Program();
            var recorder = new ChatRecorder(new RecordingSink(), new ChatRecord(), null);
            using (var session = new ChatSession(agent, recorder) { Earlier = recorder.EarlierConversation })
            {
                await Say(session, recorder, "Hello");
                Assert.Equal("Hello", Assert.Single(agent.Told));
            }
        }

        [Fact]
        public async Task A_program_that_was_started_again_is_told_the_conversation_again()
        {
            var agent = new Program();
            var recorder = new ChatRecorder(new RecordingSink(), new ChatRecord(), null);
            using (var session = new ChatSession(agent, recorder) { Earlier = recorder.EarlierConversation })
            {
                await Say(session, recorder, "My name is Ann");
                agent.Stop(); // it crashed or was updated
                await Say(session, recorder, "What is my name?");

                Assert.Contains("My name is Ann", agent.Told[1]);
                Assert.Single(Lines(agent.Told[1])); // the new message is not repeated as an earlier one
            }
        }

        [Fact]
        public async Task A_start_without_a_message_does_not_use_the_conversation_up()
        {
            var agent = new Program();
            var recorder = new ChatRecorder(new RecordingSink(), Saved(), null);
            using (var session = new ChatSession(agent, recorder) { Earlier = recorder.EarlierConversation })
            {
                Assert.Null(await session.PrepareAsync());
                await Say(session, recorder, "Go on");
                Assert.Contains("330 m", Assert.Single(agent.Told));
            }
        }

        // ---- the built-in agent keeps its own history ----

        private static BuiltInAgentConnection BuiltIn(FakeHandler handler, IChatSink sink, string model = "m") => new BuiltInAgentConnection(
            new HttpClient(handler), new BuiltInAgentSettings { BaseUrl = "https://provider.test/v1", ApiKey = "test" }, model, "system",
            new ToolSet(new WriteModeSwitch(), new FakeConfirmations(), null), sink);

        [Fact]
        public async Task The_built_in_agent_with_its_own_history_is_not_told_twice()
        {
            var handler = new FakeHandler((i, r, b) => FakeHandler.Sse(FakeHandler.TextDelta("ok", "stop")));
            var recorder = new ChatRecorder(new RecordingSink(), Saved(), null);
            var agent = BuiltIn(handler, recorder);
            agent.RestoreHistory(new JArray(new JObject { ["role"] = "user", ["content"] = "Build the tower, 330 m" }, new JObject { ["role"] = "assistant", ["content"] = "done" }));
            using (var session = new ChatSession(agent, recorder) { Earlier = recorder.EarlierConversation })
            {
                await Say(session, recorder, "Go on");
                Assert.DoesNotContain("57 m", Assert.Single(handler.Bodies));
            }
        }

        [Fact]
        public async Task A_failed_start_does_not_cost_the_built_in_agent_its_history()
        {
            var recorder = new ChatRecorder(new RecordingSink(), Saved(), null);
            var agent = BuiltIn(new FakeHandler((i, r, b) => throw new InvalidOperationException("no request expected")), recorder, model: "");
            agent.RestoreHistory(new JArray(new JObject { ["role"] = "user", ["content"] = "Build the tower, 330 m" }, new JObject { ["role"] = "assistant", ["content"] = "done" }));
            using (var session = new ChatSession(agent, recorder) { Earlier = recorder.EarlierConversation })
            {
                await Say(session, recorder, "Go on");
                Assert.False(agent.IsStarted);
                Assert.Equal(2, agent.ExportHistory().Count);
            }
        }

        [Fact]
        public async Task The_built_in_agent_goes_on_with_a_chat_of_a_program_and_keeps_it()
        {
            var handler = new FakeHandler((i, r, b) => i == 0
                ? FakeHandler.Json(HttpStatusCode.BadRequest, "{\"error\":{\"message\":\"busy\"}}")
                : FakeHandler.Sse(FakeHandler.TextDelta("ok", "stop")));
            var recorder = new ChatRecorder(new RecordingSink(), Saved(), null);
            var agent = BuiltIn(handler, recorder);
            using (var session = new ChatSession(agent, recorder) { Earlier = recorder.EarlierConversation })
            {
                await Say(session, recorder, "Go on"); // refused: the agent takes the message back
                await Say(session, recorder, "Go on");
                await Say(session, recorder, "Next");

                Assert.Contains("57 m", handler.Bodies[1]);
                Assert.Contains("57 m", agent.ExportHistory().ToString()); // so it is there after the next opening too
                Assert.Equal(1, handler.Bodies[2].Split(new[] { "57 m" }, StringSplitOptions.None).Length - 1);
            }
        }

        // ---- the text ----

        [Fact]
        public void A_long_conversation_keeps_the_task_and_the_newest_messages()
        {
            var items = new List<TranscriptItem> { Item(TranscriptKind.User, "THE TASK") };
            for (var i = 0; i < 200; i++)
                items.Add(Item(TranscriptKind.Assistant, "step " + i + " " + new string('x', 200)));
            items.Add(Item(TranscriptKind.User, "new"));

            var text = EarlierConversation.Text(items, 5000);

            Assert.Contains("THE TASK", text);
            Assert.Contains("step 199 ", text);
            Assert.DoesNotContain("step 5 ", text);
            Assert.Contains("left out", text);
            Assert.InRange(text.Length, 3000, 7000);
        }

        [Fact]
        public void The_end_of_one_huge_answer_is_kept()
        {
            var text = EarlierConversation.Text(new[]
            {
                Item(TranscriptKind.User, "THE TASK"),
                Item(TranscriptKind.Assistant, "BEGIN " + new string('x', 50000) + " Shall I go on?"),
                Item(TranscriptKind.User, "yes"),
            }, 5000);

            Assert.Contains("THE TASK", text);
            Assert.Contains("Shall I go on?", text);
            Assert.DoesNotContain("BEGIN", text);
            Assert.InRange(text.Length, 3000, 7000);
        }

        [Fact]
        public void Without_earlier_messages_there_is_no_text()
        {
            Assert.Null(EarlierConversation.Text(new TranscriptItem[0]));
            Assert.Null(EarlierConversation.Text(new[] { Item(TranscriptKind.Notice, "n"), Item(TranscriptKind.User, "hello") }));
        }
    }
}
