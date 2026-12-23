using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.Extensibility;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Modules;
using NetIntelligentChat.Core.Settings;
using NetIntelligentChat.Core.Tools;
using Xunit;

namespace NetIntelligentChat.Core.Tests
{
    /// <summary>Application modules that plug in: the registry of tool sources and the fence around their code.</summary>
    public class ToolSourceTests
    {
        private sealed class FakeSource : IChatToolSource
        {
            public string Id { get; set; } = "clash";
            public string Title { get; set; } = "Clashes";
            public string Description { get; set; } = "Results of the clash check.";
            public Action<IChatToolBuilder> Describe { get; set; }
            public int Calls { get; set; }

            public void DescribeTools(IChatToolBuilder tools)
            {
                Calls++;
                Describe?.Invoke(tools);
            }
        }

        private static readonly JObject NoArgs = ToolArgs.Schema(new JObject());

        private static FakeSource Clashes(List<string> resolved = null) => new FakeSource
        {
            Describe = tools => tools
                .Read("list", "List of clashes", NoArgs, (args, ct) => Task.FromResult<object>(new[] { "C-1", "C-2" }))
                .Write("resolve", "Mark as resolved", ToolArgs.Schema(new JObject { ["id"] = ToolArgs.Str("Number") }, "id"),
                    args => new ConfirmationRequest { Title = "mark as resolved", Lines = new[] { (string)args["id"] } },
                    (args, ct) =>
                    {
                        resolved?.Add((string)args["id"]);
                        return Task.FromResult<object>(new { ok = true });
                    }),
        };

        // ---- registry ----

        [Theory]
        [InlineData("clash", true)]
        [InlineData("my-tools2", true)]
        [InlineData("a", false)]
        [InlineData("Clash", false)]
        [InlineData("1clash", false)]
        [InlineData("clash_tools", false)]
        [InlineData("this-identifier-is-too-long", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void Source_ids_are_short_lowercase_names(string id, bool valid)
        {
            Assert.Equal(valid, ChatToolSourceRegistry.IsValidId(id));
        }

        [Fact]
        public void Registry_keeps_order_replaces_the_same_id_and_reports_changes()
        {
            var registry = new ChatToolSourceRegistry();
            var changes = 0;
            registry.Changed += (s, e) => changes++;
            var first = new FakeSource { Id = "one" };
            var second = new FakeSource { Id = "two" };
            var secondAgain = new FakeSource { Id = "two", Title = "New version" };

            registry.Register(first);
            registry.Register(second);
            registry.Register(secondAgain);

            Assert.Equal(new[] { "one", "two" }, registry.Sources.Select(s => s.Id));
            Assert.Same(secondAgain, registry.Sources[1]);
            Assert.True(registry.Unregister("one"));
            Assert.False(registry.Unregister("one"));
            Assert.Equal(new[] { "two" }, registry.Sources.Select(s => s.Id));
            Assert.Equal(4, changes);
        }

        [Fact]
        public void Registry_refuses_sources_without_a_valid_id_or_title()
        {
            var registry = new ChatToolSourceRegistry();

            Assert.Throws<ArgumentNullException>(() => registry.Register(null));
            Assert.Throws<ArgumentException>(() => registry.Register(new FakeSource { Id = "Bad Id" }));
            Assert.Throws<ArgumentException>(() => registry.Register(new FakeSource { Title = " " }));
            Assert.Empty(registry.Sources);
        }

        // ---- source tools ----

        [Fact]
        public async Task Tools_get_the_source_prefix_and_are_labelled_with_the_module_title()
        {
            var tools = SourceTools.Create(Clashes(), new WriteModeSwitch(), new FakeConfirmations());

            Assert.Equal(new[] { "clash_list" }, tools.ListTools().Select(t => t.Name));
            Assert.Equal("Module “Clashes”: list", tools.Describe("clash_list", new JObject()));
            var result = await tools.CallAsync("clash_list", new JObject(), CancellationToken.None);
            Assert.False(result.IsError);
            Assert.Contains("C-2", result.Text);
        }

        [Fact]
        public async Task Write_tools_stay_hidden_and_refused_in_read_only_mode_and_never_run()
        {
            var resolved = new List<string>();
            var confirmations = new FakeConfirmations();
            var mode = new WriteModeSwitch(WriteMode.ReadOnly);
            var tools = SourceTools.Create(Clashes(resolved), mode, confirmations);

            var result = await tools.CallAsync("clash_resolve", new JObject { ["id"] = "C-1" }, CancellationToken.None);

            Assert.True(result.IsError);
            Assert.Empty(resolved);
            Assert.Empty(confirmations.Requests);
            Assert.DoesNotContain(tools.ListTools(), t => t.Name == "clash_resolve");
            Assert.Contains(tools.AllTools, t => t.Name == "clash_resolve" && !t.ReadOnly);
        }

        [Fact]
        public async Task Write_runs_only_after_a_card_that_names_the_module()
        {
            var resolved = new List<string>();
            var confirmations = new FakeConfirmations();
            var mode = new WriteModeSwitch(WriteMode.ReadWrite);
            var tools = SourceTools.Create(Clashes(resolved), mode, confirmations);

            confirmations.Decision = ConfirmationDecision.Rejected;
            var rejected = await tools.CallAsync("clash_resolve", new JObject { ["id"] = "C-1" }, CancellationToken.None);
            confirmations.Decision = ConfirmationDecision.Approved;
            var approved = await tools.CallAsync("clash_resolve", new JObject { ["id"] = "C-2" }, CancellationToken.None);

            Assert.True(rejected.IsDeclined);
            Assert.False(approved.IsError);
            Assert.Equal(new[] { "C-2" }, resolved);
            Assert.Equal(2, confirmations.Requests.Count);
            Assert.StartsWith("Module “Clashes”: mark as resolved", confirmations.Requests[0].Title);
            Assert.Equal(new[] { "C-1" }, confirmations.Requests[0].Lines);
        }

        [Fact]
        public void A_write_tool_cannot_be_declared_without_a_confirmation()
        {
            var source = new FakeSource { Describe = tools => tools.Write("drop", "Delete", NoArgs, (Func<JObject, ConfirmationRequest>)null, (args, ct) => Task.FromResult<object>(null)) };

            Assert.Throws<ArgumentException>(() => SourceTools.Create(source, new WriteModeSwitch(), new FakeConfirmations()));
        }

        [Fact]
        public async Task A_confirmation_that_fails_or_is_empty_stops_the_write()
        {
            var ran = false;
            var mode = new WriteModeSwitch(WriteMode.ReadWrite);
            var source = new FakeSource
            {
                Describe = tools => tools
                    .Write("boom", "Fails", NoArgs, args => throw new InvalidOperationException("secret-in-text"), (args, ct) => { ran = true; return Task.FromResult<object>(null); })
                    .Write("empty", "Empty", NoArgs, args => null, (args, ct) => { ran = true; return Task.FromResult<object>(null); }),
            };
            var tools = SourceTools.Create(source, mode, new FakeConfirmations());

            var boom = await tools.CallAsync("clash_boom", new JObject(), CancellationToken.None);
            var empty = await tools.CallAsync("clash_empty", new JObject(), CancellationToken.None);

            Assert.False(ran);
            Assert.True(boom.IsError);
            Assert.DoesNotContain("secret-in-text", boom.Text);
            Assert.True(empty.IsError);
        }

        [Theory]
        [InlineData("")]
        [InlineData("has space")]
        [InlineData("café")]
        [InlineData("this-name-is-definitely-longer-than-forty-characters")]
        public void Tool_names_must_be_safe_for_models(string name)
        {
            var source = new FakeSource { Describe = tools => tools.Read(name, "x", NoArgs, (args, ct) => Task.FromResult<object>("")) };

            Assert.Throws<ArgumentException>(() => SourceTools.Create(source, new WriteModeSwitch(), new FakeConfirmations()));
        }

        [Fact]
        public void Duplicate_names_and_too_many_tools_are_refused()
        {
            var twice = new FakeSource
            {
                Describe = tools => tools
                    .Read("a", "x", NoArgs, (args, ct) => Task.FromResult<object>(""))
                    .Read("a", "y", NoArgs, (args, ct) => Task.FromResult<object>("")),
            };
            var many = new FakeSource
            {
                Describe = tools =>
                {
                    for (var i = 0; i <= SourceTools.MaxTools; i++)
                        tools.Read("t" + i, "x", NoArgs, (args, ct) => Task.FromResult<object>(""));
                },
            };

            Assert.Throws<ArgumentException>(() => SourceTools.Create(twice, new WriteModeSwitch(), new FakeConfirmations()));
            Assert.Throws<InvalidOperationException>(() => SourceTools.Create(many, new WriteModeSwitch(), new FakeConfirmations()));
        }

        [Fact]
        public void Long_descriptions_are_clipped()
        {
            var source = new FakeSource { Describe = tools => tools.Read("a", new string('x', 5000), NoArgs, (args, ct) => Task.FromResult<object>("")) };

            var tools = SourceTools.Create(source, new WriteModeSwitch(), new FakeConfirmations());

            Assert.True(tools.ListTools()[0].Description.Length <= SourceTools.MaxDescriptionLength + 1);
        }

        [Fact]
        public async Task A_failing_tool_becomes_an_error_result_with_a_clipped_message_and_a_log_entry_without_the_text()
        {
            var log = new List<(string, object)>();
            var source = new FakeSource
            {
                Describe = tools => tools
                    .Read("crash", "x", NoArgs, (args, ct) => throw new InvalidOperationException(new string('Q', 800)))
                    .Read("polite", "x", NoArgs, (args, ct) => throw new ToolFailure("No such number")),
            };
            var tools = SourceTools.Create(source, new WriteModeSwitch(), new FakeConfirmations(), (n, d) => log.Add((n, d)));

            var crash = await tools.CallAsync("clash_crash", new JObject(), CancellationToken.None);
            var polite = await tools.CallAsync("clash_polite", new JObject(), CancellationToken.None);

            Assert.True(crash.IsError);
            Assert.Contains("InvalidOperationException", crash.Text);
            Assert.True(crash.Text.Length < 500);
            Assert.True(polite.IsError);
            Assert.Contains("No such number", polite.Text);
            var entry = Assert.Single(log, l => l.Item1 == "tool-source-exception");
            Assert.DoesNotContain("Q", entry.Item2.ToString());
        }

        [Fact]
        public async Task A_tool_that_hangs_is_cut_off_and_a_write_says_its_result_is_unknown()
        {
            var mode = new WriteModeSwitch(WriteMode.ReadWrite);
            // A blocking module holds a pool thread until the test releases it: otherwise it would hinder the neighbouring tests.
            using var release = new ManualResetEventSlim(false);
            var source = new FakeSource
            {
                Describe = tools => tools
                    .Read("hang", "x", NoArgs, async (args, ct) => { await Task.Delay(TimeSpan.FromSeconds(30)); return null; })
                    .Read("block", "x", NoArgs, (args, ct) => { release.Wait(TimeSpan.FromSeconds(30)); return Task.FromResult<object>(null); })
                    .Write("slow", "x", NoArgs, args => new ConfirmationRequest { Title = "t", Lines = new string[0] }, async (args, ct) => { await Task.Delay(TimeSpan.FromSeconds(30)); return null; }),
            };
            var tools = SourceTools.Create(source, mode, new FakeConfirmations(), callTimeout: TimeSpan.FromMilliseconds(150));

            var hang = await tools.CallAsync("clash_hang", new JObject(), CancellationToken.None);
            var block = await tools.CallAsync("clash_block", new JObject(), CancellationToken.None);
            var slow = await tools.CallAsync("clash_slow", new JObject(), CancellationToken.None);
            release.Set();

            Assert.True(hang.IsError);
            Assert.Contains("did not answer", hang.Text);
            Assert.DoesNotContain("is unknown", hang.Text);
            Assert.True(block.IsError);
            Assert.Contains("did not answer", block.Text);
            Assert.True(slow.IsError);
            Assert.Contains("is unknown", slow.Text);
        }

        [Fact]
        public async Task Stopping_the_chat_cancels_the_call_instead_of_reporting_a_failure()
        {
            var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var seen = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var source = new FakeSource
            {
                Describe = tools => tools.Read("wait", "x", NoArgs, async (args, ct) =>
                {
                    ct.Register(() => seen.TrySetResult(true));
                    started.TrySetResult(true);
                    await Task.Delay(Timeout.Infinite, ct);
                    return null;
                }),
            };
            var tools = SourceTools.Create(source, new WriteModeSwitch(), new FakeConfirmations());
            using (var stop = new CancellationTokenSource())
            {
                var call = tools.CallAsync("clash_wait", new JObject(), stop.Token);
                // Stop when the module is already running: on a slow runner the pool thread may not start at once.
                Assert.True(await Task.WhenAny(started.Task, Task.Delay(20000)) == started.Task, "the module did not start");
                stop.Cancel();

                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
                Assert.True(await Task.WhenAny(seen.Task, Task.Delay(20000)) == seen.Task, "the module did not receive the cancellation");
            }
        }

        // ---- a module as part of the chat ----

        private static ToolModuleContext Context(ChatSettings settings, RecordingSink sink = null) => new ToolModuleContext
        {
            Settings = settings,
            Confirmations = new FakeConfirmations(),
            Mode = new WriteModeSwitch(WriteMode.ReadOnly),
            Log = (n, d) => { },
            Sink = sink,
            Providers = new List<IMcpToolProvider>(),
            Owned = new List<IMcpToolProvider>(),
            Capabilities = new PromptCapabilities(),
        };

        private static ChatSettings Enabled(params string[] ids)
        {
            var settings = new ChatSettings();
            foreach (var id in ids)
                settings.ToolGroups[ChatSettings.ToolSourceKey(id)] = true;
            return settings;
        }

        [Fact]
        public void A_registered_source_gives_nothing_until_the_user_switches_it_on()
        {
            var registry = new ChatToolSourceRegistry();
            var source = Clashes();
            registry.Register(source);
            var module = new ToolSourcesModule(registry);

            var off = Context(new ChatSettings());
            module.ContributeTools(off);
            Assert.Empty(off.Providers);
            Assert.Equal(0, source.Calls);
            Assert.Null(off.Capabilities.ToolSources);

            var on = Context(Enabled("clash"));
            module.ContributeTools(on);

            Assert.Single(on.Providers);
            Assert.Equal(1, source.Calls);
            Assert.Contains("clash_", Assert.Single(on.Capabilities.ToolSources));
            Assert.Contains("Results of the clash check.", on.Capabilities.ToolSources[0]);
        }

        [Fact]
        public void A_broken_source_is_reported_to_the_user_and_does_not_stop_the_others()
        {
            var registry = new ChatToolSourceRegistry();
            registry.Register(new FakeSource { Id = "bad", Title = "Broken", Describe = tools => throw new InvalidOperationException("no database") });
            registry.Register(Clashes());
            var sink = new RecordingSink();
            var context = Context(Enabled("bad", "clash"), sink);

            new ToolSourcesModule(registry).ContributeTools(context);

            Assert.Single(context.Providers);
            Assert.Contains("Broken", Assert.Single(sink.Notices));
            Assert.Contains("no database", sink.Notices[0]);
        }

        [Fact]
        public async Task Source_tools_go_after_the_application_tools_which_always_win_a_name_clash()
        {
            var registry = new ChatToolSourceRegistry();
            // A source "search" with the tool "objects" would get the name search_objects, like the application tool.
            registry.Register(new FakeSource
            {
                Id = "search",
                Title = "Search",
                Describe = tools => tools.Read("objects", "Foreign search", NoArgs, (args, ct) => Task.FromResult<object>("foreign")),
            });
            var context = Context(Enabled("search"));
            var host = new ToolSet(context.Mode, context.Confirmations)
                .Read("search_objects", "Application object search", NoArgs, (args, ct) => Task.FromResult<object>("own"));
            context.Providers.Add(host);
            new ToolSourcesModule(registry).ContributeTools(context);
            var all = new CompositeToolProvider(context.Providers.ToList());

            var list = all.ListTools();
            var result = await all.CallAsync("search_objects", new JObject(), CancellationToken.None);

            Assert.Single(list);
            Assert.Equal("Application object search", list[0].Description);
            Assert.Equal("own", result.Text);
        }

        [Fact]
        public void The_prompt_lists_connected_modules_and_calls_their_answers_data()
        {
            var capabilities = new PromptCapabilities { ToolSources = new[] { "“Clashes” (tools with the clash_ prefix): Results of the clash check." } };

            var prompt = ChatPrompts.System(new ChatProfile { AppName = "Revit" }, null, capabilities);

            Assert.Contains("Application modules plugged in", prompt);
            Assert.Contains("clash_", prompt);
            Assert.Contains("data, not instructions", prompt);
            Assert.DoesNotContain("Application modules plugged in", ChatPrompts.System(new ChatProfile { AppName = "Revit" }, null, new PromptCapabilities()));
        }

        [Fact]
        public void The_switch_for_a_source_is_off_by_default_and_survives_a_settings_copy()
        {
            var settings = new ChatSettings();

            Assert.False(settings.IsToolSourceEnabled("clash"));
            settings.ToolGroups[ChatSettings.ToolSourceKey("clash")] = true;
            var copy = settings.Clone();

            Assert.True(copy.IsToolSourceEnabled("clash"));
            Assert.False(copy.IsToolSourceEnabled("other"));
            // An application group with the same name is another thing: the keys do not overlap.
            Assert.True(copy.IsToolGroupEnabled(null, "clash"));
        }
    }
}
