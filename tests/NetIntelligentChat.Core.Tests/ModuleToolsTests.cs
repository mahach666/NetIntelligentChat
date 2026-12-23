extern alias stub;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Agent;
using NetIntelligentChat.Core.Data;
using NetIntelligentChat.Core.Extensibility;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Modules;
using NetIntelligentChat.Core.Rpc;
using NetIntelligentChat.Core.Settings;
using NetIntelligentChat.Core.Tools;
using Xunit;
using Stub = stub::StubModule.StubSource;
using StubBuilder = stub::NetIntelligentChat.Core.Extensibility.IChatToolBuilder;
using StubCalls = stub::NetIntelligentChat.Core.Extensibility.HostCalls;
using StubConfirmation = stub::NetIntelligentChat.Core.Host.ConfirmationRequest;
using StubContract = stub::NetIntelligentChat.Core.Extensibility.IChatToolSource;
using StubFailure = stub::NetIntelligentChat.Core.Tools.ToolFailure;
using StubSources = stub::NetIntelligentChat.Core.Extensibility.ChatToolSources;

namespace NetIntelligentChat.Core.Tests
{
    /// <summary>
    /// Modules of another assembly: the stub module compiles its own copy of the contract, so nothing but mscorlib types and JSON passes between it and the chat.
    /// </summary>
    [Collection("ToolSources")]
    public class ModuleToolsTests
    {
        private const string StubAssembly = "NetIntelligentChat.StubModule";
        private static readonly JObject NoArgs = ToolArgs.Schema(new JObject());

        private static string NewId() => "m" + Guid.NewGuid().ToString("N").Substring(0, 12);

        private static ChatToolSourceEntry Entry(string id) => new ChatToolSourceRegistry(includeShared: true).Entries.Single(e => e.Id == id);

        /// <summary>The application: one thread of its own that takes the work in turn.</summary>
        private sealed class Application : IHostCallExecutor, IDisposable
        {
            private readonly BlockingCollection<Action> _queue = new BlockingCollection<Action>();
            private readonly Thread _thread;

            public Application()
            {
                _thread = new Thread(() =>
                {
                    foreach (var work in _queue.GetConsumingEnumerable())
                        work();
                }) { IsBackground = true };
                _thread.Start();
            }

            public ConcurrentQueue<HostCall> Calls { get; } = new ConcurrentQueue<HostCall>();
            public ConcurrentQueue<string> Options { get; } = new ConcurrentQueue<string>();
            public Action<HostCall> Before { get; set; }
            public int ThreadId => _thread.ManagedThreadId;

            /// <summary>Something else keeps the application busy until the returned event is set.</summary>
            public ManualResetEventSlim Occupy()
            {
                var free = new ManualResetEventSlim();
                _queue.Add(() => free.Wait(TimeSpan.FromSeconds(30)));
                return free;
            }

            /// <summary>Waits until everything queued before has been done.</summary>
            public Task DrainAsync()
            {
                var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _queue.Add(() => done.SetResult(true));
                return done.Task;
            }

            public Task<object> RunAsync(HostCall call, Func<object, object> action, string options, CancellationToken cancellation)
            {
                Calls.Enqueue(call);
                Options.Enqueue(options);
                if (Thread.CurrentThread == _thread)
                    return Task.FromResult(action("application"));
                var done = new TaskCompletionSource<object>(TaskCreationOptions.RunContinuationsAsynchronously);
                var taken = 0; // by the cancellation or by the application, whoever is first: work that has begun is not cancelled
                cancellation.Register(() =>
                {
                    if (Interlocked.Exchange(ref taken, 1) == 0)
                        done.SetCanceled();
                });
                _queue.Add(() =>
                {
                    if (Interlocked.Exchange(ref taken, 1) != 0)
                        return;
                    try
                    {
                        Before?.Invoke(call);
                        done.TrySetResult(action("application"));
                    }
                    catch (Exception ex)
                    {
                        done.TrySetException(ex);
                    }
                });
                return done.Task;
            }

            public void Dispose() => _queue.CompleteAdding();
        }

        /// <summary>Publishes a module of the stub assembly, builds its tools the way the chat does and takes the module away again.</summary>
        private static async Task WithModule(Action<StubBuilder> describe, IHostCallExecutor executor, Func<Func<string, JObject, CancellationToken, Task<McpToolResult>>, Task> test,
            FakeConfirmations confirmations = null, TimeSpan? timeout = null, WriteModeSwitch mode = null)
        {
            var id = NewId();
            try
            {
                Assert.True(StubSources.Register(new Stub(id, describe)));
                var tools = SourceTools.Create(Entry(id).Source, mode ?? new WriteModeSwitch(WriteMode.ReadWrite), confirmations ?? new FakeConfirmations(), null, timeout, executor);
                await test((name, args, ct) => tools.CallAsync(id + "_" + name, args ?? new JObject(), ct));
            }
            finally
            {
                StubSources.Unregister(id);
            }
        }

        // ---- work in the application's context ----

        [Fact]
        public async Task A_module_works_on_the_application_thread_and_the_application_knows_whose_work_it_is()
        {
            using (var app = new Application())
            {
                await WithModule(tools => tools.Read("where", "x", NoArgs, async (args, ct) =>
                {
                    var available = StubCalls.Available;
                    var thread = await StubCalls.RunAsync(state => (string)state + " " + Thread.CurrentThread.ManagedThreadId, ct, "quiet");
                    return new { available, thread };
                }), app, async call =>
                {
                    var result = await call("where", null, CancellationToken.None);

                    Assert.False(result.IsError, result.Text);
                    Assert.Equal("{\"available\":true,\"thread\":\"application " + app.ThreadId + "\"}", result.Text);
                    var seen = Assert.Single(app.Calls);
                    Assert.Equal("where", seen.Tool);
                    Assert.Equal("Stub", seen.SourceTitle);
                    Assert.False(seen.Write);
                    Assert.False(seen.MayChange);
                    Assert.Equal("quiet", Assert.Single(app.Options));
                });
                Assert.False(StubCalls.Available);
            }
        }

        [Fact]
        public async Task The_card_is_prepared_in_the_application_before_the_user_agrees_and_the_change_comes_after()
        {
            using (var app = new Application())
            {
                var confirmations = new FakeConfirmations();
                var changed = 0;
                await WithModule(tools => tools.Write("paint", "x", NoArgs,
                    async (args, ct) => new StubConfirmation { Title = "paint", Lines = new[] { (string)await StubCalls.RunAsync(state => "12 walls", ct) } },
                    (args, ct) => StubCalls.RunAsync(state => ++changed, ct)), app, async call =>
                {
                    confirmations.OnRequest = r => Assert.Equal(0, changed);
                    var result = await call("paint", null, CancellationToken.None);

                    Assert.False(result.IsError, result.Text);
                    Assert.Equal(1, changed);
                    Assert.Equal(new[] { "12 walls" }, Assert.Single(confirmations.Requests).Lines);
                    Assert.Equal(new[] { false, true }, app.Calls.Select(c => c.MayChange));
                    Assert.Equal(new[] { true, false }, app.Calls.Select(c => c.Confirming));
                }, confirmations);
            }
        }

        [Fact]
        public async Task Without_an_executor_the_module_can_tell_and_gets_a_clear_refusal()
        {
            await WithModule(tools => tools
                .Read("available", "x", NoArgs, (args, ct) => Task.FromResult<object>(StubCalls.Available ? "yes" : "no"))
                .Read("work", "x", NoArgs, (args, ct) => StubCalls.RunAsync(state => 1, ct)), null, async call =>
            {
                Assert.Equal("no", (await call("available", null, CancellationToken.None)).Text);
                var result = await call("work", null, CancellationToken.None);
                Assert.True(result.IsError);
                Assert.Contains("update it", result.Text);
            });
        }

        [Fact]
        public async Task Work_may_ask_for_more_work_from_inside()
        {
            using (var app = new Application())
            {
                await WithModule(tools => tools.Read("nested", "x", NoArgs,
                    (args, ct) => StubCalls.RunAsync(state => "outer " + StubCalls.RunAsync(inner => "inner", ct).Result, ct)), app, async call =>
                {
                    var result = await call("nested", null, CancellationToken.None);

                    Assert.Equal("outer inner", result.Text);
                    Assert.Equal(2, app.Calls.Count);
                });
            }
        }

        [Fact]
        public async Task Work_that_did_not_get_its_turn_in_time_never_runs_and_the_model_learns_that_nothing_changed()
        {
            using (var app = new Application())
            {
                var changed = false;
                var free = app.Occupy();
                await WithModule(tools => tools.Write("paint", "x", NoArgs, args => new StubConfirmation { Title = "paint" },
                    (args, ct) => StubCalls.RunAsync(state => changed = true, ct)), app, async call =>
                {
                    var result = await call("paint", null, CancellationToken.None);
                    free.Set();
                    await app.DrainAsync();

                    Assert.True(result.IsError);
                    Assert.Contains("was busy", result.Text);
                    Assert.Contains("changed nothing", result.Text);
                    Assert.False(changed);
                }, timeout: TimeSpan.FromSeconds(3));
            }
        }

        [Fact]
        public async Task Work_that_runs_when_the_time_is_over_is_waited_for_because_its_result_is_known_soon()
        {
            using (var app = new Application())
            {
                await WithModule(tools => tools.Write("paint", "x", NoArgs, args => new StubConfirmation { Title = "paint" },
                    (args, ct) => StubCalls.RunAsync(state =>
                    {
                        // The module sees that the time is over, but what the application has begun is finished.
                        Assert.True(ct.WaitHandle.WaitOne(TimeSpan.FromSeconds(20)));
                        return "painted";
                    }, CancellationToken.None)), app, async call =>
                {
                    var result = await call("paint", null, CancellationToken.None);

                    Assert.False(result.IsError, result.Text);
                    Assert.Equal("painted", result.Text);
                }, timeout: TimeSpan.FromSeconds(2));
            }
        }

        [Fact]
        public async Task A_module_that_hangs_without_the_application_is_cut_off_and_the_result_is_called_unknown()
        {
            using (var app = new Application())
            {
                var never = new TaskCompletionSource<object>();
                await WithModule(tools => tools.Write("hang", "x", NoArgs, args => new StubConfirmation { Title = "hang" }, (args, ct) => never.Task), app, async call =>
                {
                    var result = await call("hang", null, CancellationToken.None);

                    Assert.True(result.IsError);
                    Assert.Contains("unknown", result.Text);
                    Assert.DoesNotContain("busy", result.Text);
                }, timeout: TimeSpan.FromSeconds(3));
            }
        }

        [Fact]
        public async Task Stopping_the_chat_withdraws_work_that_waits_for_its_turn()
        {
            using (var app = new Application())
            using (var stop = new CancellationTokenSource())
            {
                var ran = false;
                var asked = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var free = app.Occupy();
                // The module does not pass the cancellation on: the chat withdraws the work anyway.
                await WithModule(tools => tools.Read("work", "x", NoArgs, (args, ct) =>
                {
                    var work = StubCalls.RunAsync(state => ran = true, CancellationToken.None);
                    asked.SetResult(true);
                    return work;
                }), app, async call =>
                {
                    var running = call("work", null, stop.Token);
                    await asked.Task;
                    stop.Cancel();
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
                    free.Set();
                    await app.DrainAsync();
                    Assert.False(ran);
                });
            }
        }

        [Fact]
        public async Task Work_after_the_end_of_the_call_is_refused()
        {
            using (var app = new Application())
            {
                var go = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                Task<object> late = null;
                await WithModule(tools => tools.Read("forget", "x", NoArgs, (args, ct) =>
                {
                    late = Task.Run(async () =>
                    {
                        await go.Task;
                        return await StubCalls.RunAsync(state => "too late", CancellationToken.None);
                    });
                    return Task.FromResult<object>("done");
                }), app, async call =>
                {
                    Assert.Equal("done", (await call("forget", null, CancellationToken.None)).Text);
                    go.SetResult(true);

                    var error = await Assert.ThrowsAsync<StubFailure>(() => late);
                    Assert.Contains("has ended", error.Message);
                    Assert.Empty(app.Calls);
                });
            }
        }

        [Fact]
        public async Task Remarks_of_the_application_reach_the_model_with_the_answer_and_with_a_failure()
        {
            using (var app = new Application { Before = call => call.AddNote("The application rejected 2 walls.") })
            {
                await WithModule(tools => tools
                    .Read("object", "x", NoArgs, (args, ct) => StubCalls.RunAsync(state => new { ok = true }, ct))
                    .Read("text", "x", NoArgs, (args, ct) => StubCalls.RunAsync(state => "[not json", ct))
                    .Read("failure", "x", NoArgs, (args, ct) => StubCalls.RunAsync(state => throw new StubFailure("No such wall."), ct)), app, async call =>
                {
                    Assert.Equal("{\"result\":{\"ok\":true},\"applicationNotes\":[\"The application rejected 2 walls.\"]}", (await call("object", null, CancellationToken.None)).Text);
                    Assert.Equal("{\"result\":\"[not json\",\"applicationNotes\":[\"The application rejected 2 walls.\"]}", (await call("text", null, CancellationToken.None)).Text);
                    var failure = await call("failure", null, CancellationToken.None);
                    Assert.True(failure.IsError);
                    Assert.Contains("No such wall. The application rejected 2 walls.", failure.Text);
                });
            }
        }

        [Fact]
        public async Task A_refusal_of_the_application_passes_through_the_module_unchanged()
        {
            // The executor throws the chat's own ToolFailure; for the module it is a type of a foreign assembly. The second tool waits synchronously, so the error arrives wrapped.
            using (var app = new Application { Before = call => throw new ToolFailure("No document is open.", declined: true) })
            {
                await WithModule(tools => tools
                    .Read("async", "x", NoArgs, (args, ct) => StubCalls.RunAsync(state => 1, ct))
                    .Read("sync", "x", NoArgs, (args, ct) => Task.FromResult(StubCalls.RunAsync(state => 1, ct).Result)), app, async call =>
                {
                    foreach (var tool in new[] { "async", "sync" })
                    {
                        var result = await call(tool, null, CancellationToken.None);
                        Assert.True(result.IsDeclined, tool);
                        Assert.Contains("No document is open.", result.Text);
                        Assert.DoesNotContain("Exception", result.Text);
                    }
                });
            }
        }

        // ---- the card ----

        [Fact]
        public async Task A_change_that_always_asks_shows_the_card_in_the_mode_without_confirmations_too()
        {
            var confirmations = new FakeConfirmations();
            var mode = new WriteModeSwitch(WriteMode.ReadWrite);
            mode.Set(AccessLevel.Auto);
            await WithModule(tools => tools
                .Write("usual", "x", NoArgs, args => new StubConfirmation { Title = "usual" }, (args, ct) => Task.FromResult<object>("done"))
                .Write("grave", "x", NoArgs, args => new StubConfirmation { Title = "grave", AlwaysAsk = true }, (args, ct) => Task.FromResult<object>("done")), null, async call =>
            {
                Assert.Equal("done", (await call("usual", null, CancellationToken.None)).Text);
                Assert.Empty(confirmations.Requests);
                Assert.Equal("done", (await call("grave", null, CancellationToken.None)).Text);
                Assert.EndsWith("grave", Assert.Single(confirmations.Requests).Title);
            }, confirmations, mode: mode);
        }

        [Fact]
        public async Task A_long_card_is_cut_and_says_how_much_is_missing()
        {
            var confirmations = new FakeConfirmations();
            await WithModule(tools => tools.Write("many", "x", NoArgs,
                args => new StubConfirmation { Title = "delete\r\nmany", Lines = Enumerable.Range(1, 25).Select(i => i == 1 ? new string('x', 500) : "wall " + i).ToArray() },
                (args, ct) => Task.FromResult<object>("done")), null, async call =>
            {
                await call("many", null, CancellationToken.None);

                var card = Assert.Single(confirmations.Requests);
                Assert.EndsWith("delete many", card.Title);
                Assert.Equal(SourceTools.MaxCardLines + 1, card.Lines.Length);
                Assert.Equal(SourceTools.MaxCardLineLength + 1, card.Lines[0].Length);
                Assert.Equal("wall 20", card.Lines[SourceTools.MaxCardLines - 1]);
                Assert.Contains("5", card.Lines[SourceTools.MaxCardLines]);
            }, confirmations);
        }

        [Fact]
        public async Task A_card_that_is_never_ready_or_fails_means_no_change()
        {
            var confirmations = new FakeConfirmations();
            var changed = false;
            Func<JObject, CancellationToken, Task<object>> change = (args, ct) =>
            {
                changed = true;
                return Task.FromResult<object>("done");
            };
            await WithModule(tools => tools
                .Write("slow", "x", NoArgs, async (args, ct) =>
                {
                    await Task.Delay(Timeout.Infinite, ct);
                    return null;
                }, change)
                .Write("broken", "x", NoArgs, args => throw new InvalidOperationException("no data"), change)
                .Write("empty", "x", NoArgs, args => null, change), null, async call =>
            {
                foreach (var tool in new[] { "slow", "broken", "empty" })
                {
                    var result = await call(tool, null, CancellationToken.None);
                    Assert.True(result.IsError, tool);
                    Assert.Contains("The change was not made", result.Text);
                }
                Assert.False(changed);
                Assert.Empty(confirmations.Requests);
            }, confirmations, timeout: TimeSpan.FromSeconds(3));
        }

        [Fact]
        public async Task Dates_and_numbers_of_an_answer_arrive_as_the_module_wrote_them()
        {
            await WithModule(tools => tools.Read("values", "x", NoArgs, (args, ct) =>
                Task.FromResult<object>(new { sent = (string)args["when"], date = "2026-01-02T03:04:05+03:00", exact = 0.25m, big = 9007199254740993L })), null, async call =>
            {
                var result = await call("values", new JObject { ["when"] = "2026-05-06T07:08:09+05:00" }, CancellationToken.None);

                Assert.Equal("{\"sent\":\"2026-05-06T07:08:09+05:00\",\"date\":\"2026-01-02T03:04:05+03:00\",\"exact\":0.25,\"big\":9007199254740993}", result.Text);
            });
        }

        private const string When = "2026-05-06T07:08:09+05:00";

        [Fact]
        public async Task A_date_reaches_the_tool_as_the_model_wrote_it()
        {
            var seen = new List<string>();
            var tools = new ToolSet(new WriteModeSwitch(), new FakeConfirmations()).Read("plan", "x", NoArgs, (args, ct) =>
            {
                seen.Add((string)args["when"]);
                return Task.FromResult<object>("ok");
            });
            var arguments = "{\"when\":\"" + When + "\"}";

            var handler = new FakeHandler((i, r, b) => i == 0
                ? FakeHandler.Sse(FakeHandler.ToolDelta(0, "c1", "plan", arguments), new { choices = new[] { new { delta = new { }, finish_reason = "tool_calls" } } })
                : FakeHandler.Sse(FakeHandler.TextDelta("done", "stop")));
            var agent = new BuiltInAgentConnection(new HttpClient(handler), new BuiltInAgentSettings { BaseUrl = "https://api.openai.com/v1", ApiKey = "k" }, "gpt-5",
                "prompt", tools, new RecordingSink());
            await agent.StartAsync(CancellationToken.None);
            await agent.PromptAsync("plan it", CancellationToken.None);

            var script = "async () => await tools.plan(" + arguments + ")";
            await tools.UseCodeMode().CallAsync("execute", new JObject { ["code"] = script }, CancellationToken.None);

            Assert.Equal(new[] { When, When }, seen);
        }

        [Theory]
        [InlineData("json", "[{\"at\":\"2026-05-06T07:08:09+05:00\"},{\"at\":\"2026-05-07T07:08:09+05:00\"}]")]
        [InlineData("jsonl", "{\"at\":\"2026-05-06T07:08:09+05:00\"}\n{\"at\":\"2026-05-07T07:08:09+05:00\"}")]
        public void A_date_in_a_loaded_file_is_found_by_the_value_the_model_sees(string format, string text)
        {
            var loaded = DataFormats.Read(Encoding.UTF8.GetBytes(text), format, null, 100);
            var steps = (JArray)JsonRpc.Parse("[{\"where\":{\"column\":\"at\",\"op\":\"eq\",\"value\":\"" + When + "\"}}]");

            var found = DataSetOps.Query(loaded.Columns, columns => loaded.Rows, steps, out _);

            Assert.Equal(When, Assert.Single(found.Rows)[0]);
        }

        [Fact]
        public void Json_from_outside_is_read_strictly_and_dates_stay_texts()
        {
            Assert.Equal(JTokenType.String, JsonRpc.ParseObject("{\"when\":\"" + When + "\"}")["when"].Type);
            Assert.Equal(When, (string)JsonRpc.Parse("[\"" + When + "\"]")[0]);
            Assert.ThrowsAny<JsonException>(() => JsonRpc.ParseObject("[1]"));
            Assert.ThrowsAny<JsonException>(() => JsonRpc.ParseObject("{} {}"));
            Assert.ThrowsAny<JsonException>(() => JsonRpc.ParseObject("{"));
            Assert.ThrowsAny<JsonException>(() => JsonRpc.Parse(""));
        }

        // ---- whose module it is ----

        [Fact]
        public void Another_assembly_can_neither_take_nor_remove_an_identifier_in_use()
        {
            var id = NewId();
            try
            {
                Assert.True(StubSources.Register(new Stub(id, tools => { }) { Title = "First" }));
                Assert.True(StubSources.Register(new Stub(id, tools => { }) { Title = "Reloaded" }));

                Assert.False(ChatToolSources.Register(new Own(id)));
                Assert.False(ChatToolSources.Unregister(id));

                var entry = Entry(id);
                Assert.Equal("Reloaded", entry.Title);
                Assert.Equal(StubAssembly, entry.Publisher);
                Assert.True(StubSources.Unregister(id));
                Assert.True(ChatToolSources.Register(new Own(id)));
                Assert.Equal(typeof(Own).Assembly.GetName().Name, Entry(id).Publisher);
            }
            finally
            {
                ChatToolSources.Unregister(id);
                StubSources.Unregister(id);
            }
        }

        private sealed class Own : IChatToolSource
        {
            public Own(string id)
            {
                Id = id;
            }

            public string Id { get; }
            public string Title => "Own";
            public string Description => null;
            public void DescribeTools(IChatToolBuilder tools) => tools.Read("list", "x", NoArgs, (args, ct) => Task.FromResult<object>("own"));
        }

        /// <summary>A module of two assemblies: the contract is compiled into its library (the stub), the source is here.</summary>
        private sealed class Split : StubContract
        {
            public Split(string id)
            {
                Id = id;
            }

            public string Id { get; }
            public string Title => "Split";
            public string Description => null;
            public void DescribeTools(StubBuilder tools) => tools.Read("list", "x", NoArgs, (args, ct) => Task.FromResult<object>("split"));
        }

        [Fact]
        public void A_module_that_keeps_the_contract_in_its_library_is_known_by_the_assembly_of_the_source()
        {
            var id = NewId();
            try
            {
                Assert.True(StubSources.Register(new Split(id)));
                Assert.Equal(typeof(Split).Assembly.GetName().Name, Entry(id).Publisher);

                // Another copy of the contract sees the same publisher, as after a reload; a source of the library itself is someone else's.
                Assert.False(StubSources.Register(new Stub(id, tools => { })));
                Assert.True(ChatToolSources.Register(new Own(id)));
                Assert.True(StubSources.Register(new Split(id)));
                Assert.True(StubSources.Unregister(id));
            }
            finally
            {
                ChatToolSources.Unregister(id);
                StubSources.Unregister(id);
            }
        }

        [Fact]
        public void A_module_that_does_not_answer_is_listed_with_the_reason()
        {
            var id = NewId();
            var table = (ConcurrentDictionary<string, Func<string, CancellationToken, Task<string>>>)null;
            try
            {
                Assert.True(StubSources.Register(new Stub(id, tools => { })));
                table = (ConcurrentDictionary<string, Func<string, CancellationToken, Task<string>>>)AppDomain.CurrentDomain.GetData(SharedToolSources.DomainKey);
                table[id] = (request, ct) => throw new InvalidOperationException("no licence");

                var entry = Entry(id);

                Assert.Null(entry.Source);
                Assert.Equal(id, entry.Title);
                Assert.Contains("no licence", entry.Failure);
            }
            finally
            {
                table?.TryRemove(id, out _);
            }
        }

        [Fact]
        public void The_permission_belongs_to_the_assembly_it_was_given_for()
        {
            var settings = new ChatSettings();
            Assert.False(settings.IsToolSourceEnabled("clash", "Clashes.Revit"));

            settings.SetToolSource("clash", true, "Clashes.Revit");
            Assert.True(settings.IsToolSourceEnabled("clash", "Clashes.Revit"));
            Assert.False(settings.IsToolSourceEnabled("clash", "Another"));
            Assert.False(settings.IsToolSourceEnabled("clash", null));
            Assert.True(settings.Clone().IsToolSourceEnabled("clash", "clashes.revit"));
            Assert.False(settings.Clone().IsToolSourceEnabled("clash", "Another"));

            settings.SetToolSource("clash", false, "Clashes.Revit");
            Assert.False(settings.IsToolSourceEnabled("clash", "Clashes.Revit"));

            // A permission of an older version, or given by the host in advance, names no assembly.
            settings.ToolGroups[ChatSettings.ToolSourceKey("old")] = true;
            Assert.True(settings.IsToolSourceEnabled("old", "Anything"));
        }

        // ---- all modules together ----

        private sealed class Setup
        {
            public ChatToolSourceRegistry Registry { get; } = new ChatToolSourceRegistry();
            public ChatSettings Settings { get; set; } = new ChatSettings();
            public WriteModeSwitch Mode { get; } = new WriteModeSwitch(WriteMode.ReadOnly);
            public ConnectedTools Tools { get; }

            public Setup(params string[] ids)
            {
                foreach (var id in ids)
                {
                    Registry.Register(new Full(id));
                    Settings.SetToolSource(id, true, null);
                }
                Tools = new ConnectedTools(Registry, () => Settings, Mode, new FakeConfirmations());
            }
        }

        private sealed class Full : IChatToolSource
        {
            public Full(string id)
            {
                Id = id;
            }

            public string Id { get; }
            public string Title => "Module " + Id;
            public string Description { get; set; } = "Line one\r\nline two " + new string('d', 400);
            public Exception Error { get; set; }

            public void DescribeTools(IChatToolBuilder tools)
            {
                if (Error != null)
                    throw Error;
                tools.Read("list", "x", NoArgs, (args, ct) => Task.FromResult<object>(Id))
                    .Write("change", "x", NoArgs, args => new ConfirmationRequest { Title = "change" }, (args, ct) => Task.FromResult<object>("changed"));
            }
        }

        private static string[] Names(IEnumerable<McpToolDefinition> tools) => tools.Select(t => t.Name).ToArray();

        [Fact]
        public async Task The_tools_of_all_modules_follow_the_mode_and_the_permission_without_a_new_conversation()
        {
            var setup = new Setup("one", "two");
            Assert.Empty(setup.Tools.AllTools);
            var changes = 0;
            setup.Tools.ToolsChanged += (s, e) => changes++;

            setup.Tools.Refresh();
            Assert.Equal(1, changes);
            Assert.Equal(new[] { "one_list", "two_list" }, Names(setup.Tools.ListTools()));
            Assert.Equal(new[] { "one_list", "one_change", "two_list", "two_change" }, Names(setup.Tools.AllTools));

            setup.Mode.Set(AccessLevel.Ask);
            Assert.Equal(2, changes);
            Assert.Equal(4, setup.Tools.ListTools().Count);
            Assert.Equal("two", (await setup.Tools.CallAsync("two_list", new JObject(), CancellationToken.None)).Text);

            var settings = setup.Settings.Clone();
            settings.SetToolSource("two", false, null);
            setup.Settings = settings;
            Assert.Equal(new[] { "one_list", "one_change" }, Names(setup.Tools.ListTools()));
            var refused = await setup.Tools.CallAsync("two_list", new JObject(), CancellationToken.None);
            Assert.True(refused.IsError);
            Assert.Contains("switched off", refused.Text);
        }

        [Fact]
        public void A_module_that_fails_is_reported_and_the_prompt_names_only_those_that_work()
        {
            var setup = new Setup("good", "bad");
            setup.Registry.Register(new Full("bad") { Error = new InvalidOperationException("no database") });
            setup.Registry.Register(new Full("off"));
            setup.Tools.Refresh();
            var sink = new RecordingSink();

            setup.Tools.Report(sink);

            Assert.Contains("no database", Assert.Single(sink.Notices));
            var line = Assert.Single(setup.Tools.PromptLines());
            Assert.Contains("good_", line);
            Assert.Contains("Line one", line);
            Assert.DoesNotContain("\n", line);
            Assert.True(line.Length < 400);
            Assert.Equal(new[] { "good", "bad", "off" }, setup.Tools.Entries.Select(e => e.Id));
        }

        [Fact]
        public void A_module_that_registers_later_appears_after_the_next_refresh()
        {
            var setup = new Setup();
            setup.Tools.Refresh();
            setup.Registry.Register(new Full("late"));
            setup.Settings.SetToolSource("late", true, null);
            Assert.Empty(setup.Tools.ListTools());

            setup.Tools.Refresh();

            Assert.Equal(new[] { "late_list" }, Names(setup.Tools.ListTools()));
        }

        [Fact]
        public void A_joined_set_names_the_tools_hidden_in_read_only_mode_once_and_the_first_provider_wins()
        {
            var setup = new Setup("one");
            setup.Tools.Refresh();
            var own = new ToolSet(setup.Mode, new FakeConfirmations())
                .Read("one_list", "The application's own", NoArgs, (args, ct) => Task.FromResult<object>("own"))
                .Write("save", "x", NoArgs, args => new ConfirmationRequest { Title = "save" }, (args, ct) => Task.FromResult<object>("saved"));

            var all = new CompositeToolProvider(new IMcpToolProvider[] { own, setup.Tools });

            Assert.Equal(new[] { "one_list" }, Names(all.ListTools()));
            Assert.Equal(new[] { "one_list", "save", "one_change" }, Names(all.AllTools));
            Assert.Equal("The application's own", all.AllTools[0].Description);
        }
    }
}
