using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Extensibility;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Modules;
using NetIntelligentChat.Core.Settings;
using NetIntelligentChat.Core.Tools;
using Xunit;

namespace NetIntelligentChat.Core.Tests
{
    /// <summary>
    /// Связь модуля приложения с чатом без общей сборки: модуль публикует обработчик «строка JSON → строка JSON» в данных домена,
    /// чат находит его при любом порядке загрузки. Состояние домена общее на весь процесс, поэтому каждый тест берёт свой
    /// идентификатор и снимает публикацию в finally.
    /// </summary>
    public class SharedToolSourceTests
    {
        private sealed class Module : IChatToolSource
        {
            public string Id { get; set; }
            public string Title { get; set; } = "Коллизии";
            public string Description { get; set; } = "Результаты проверки коллизий.";
            public Action<IChatToolBuilder> Describe { get; set; }
            public int DescribeCalls;

            public void DescribeTools(IChatToolBuilder tools)
            {
                Interlocked.Increment(ref DescribeCalls);
                Describe?.Invoke(tools);
            }
        }

        private static readonly JObject NoArgs = ToolArgs.Schema(new JObject());
        private static int _counter;

        private static string NewId() => "sh" + Interlocked.Increment(ref _counter) + "x" + Guid.NewGuid().ToString("N").Substring(0, 6);

        private static IChatToolSource Found(string id) => new ChatToolSourceRegistry(includeShared: true).Sources.FirstOrDefault(s => s.Id == id);

        private static Module Clashes(string id, List<string> resolved = null) => new Module
        {
            Id = id,
            Describe = tools => tools
                .Read("list", "Список коллизий", NoArgs, (args, ct) => Task.FromResult<object>(new[] { "К-1", "К-2" }))
                .Read("text", "Текст", NoArgs, (args, ct) => Task.FromResult<object>("просто текст"))
                .Write("resolve", "Пометить решённой", ToolArgs.Schema(new JObject { ["id"] = ToolArgs.Str("Номер") }, "id"),
                    args => new ConfirmationRequest { Title = "пометить решённой", Lines = new[] { (string)args["id"] } },
                    (args, ct) =>
                    {
                        resolved?.Add((string)args["id"]);
                        return Task.FromResult<object>(new { ok = true, ReadBy = "модуль" });
                    }),
        };

        [Fact]
        public void A_published_source_is_found_by_the_shared_registry_with_its_title_and_description()
        {
            var id = NewId();
            try
            {
                ChatToolSources.Register(Clashes(id));

                var found = Found(id);

                Assert.NotNull(found);
                Assert.Equal("Коллизии", found.Title);
                Assert.Equal("Результаты проверки коллизий.", found.Description);
            }
            finally
            {
                ChatToolSources.Unregister(id);
            }
        }

        [Fact]
        public void A_registry_made_for_tests_does_not_see_published_sources()
        {
            var id = NewId();
            try
            {
                ChatToolSources.Register(Clashes(id));

                Assert.Empty(new ChatToolSourceRegistry().Sources);
                Assert.Contains(ChatToolSourceRegistry.Default.Sources, s => s.Id == id);
            }
            finally
            {
                ChatToolSources.Unregister(id);
            }
        }

        [Fact]
        public async Task Tools_cross_the_string_link_with_prefix_results_and_the_write_card()
        {
            var id = NewId();
            var resolved = new List<string>();
            var confirmations = new FakeConfirmations();
            try
            {
                ChatToolSources.Register(Clashes(id, resolved));
                var tools = SourceTools.Create(Found(id), new WriteModeSwitch(WriteMode.ReadWrite), confirmations);

                Assert.Equal(new[] { id + "_list", id + "_text", id + "_resolve" }, tools.ListTools().Select(t => t.Name));
                var list = await tools.CallAsync(id + "_list", new JObject(), CancellationToken.None);
                var text = await tools.CallAsync(id + "_text", new JObject(), CancellationToken.None);
                var write = await tools.CallAsync(id + "_resolve", new JObject { ["id"] = "К-2" }, CancellationToken.None);

                Assert.False(list.IsError);
                Assert.Equal("[\"К-1\",\"К-2\"]", list.Text);
                Assert.Equal("просто текст", text.Text);
                Assert.False(write.IsError);
                // Тот же стиль JSON, что у инструментов приложения: camelCase.
                Assert.Equal("{\"ok\":true,\"readBy\":\"модуль\"}", write.Text);
                Assert.Equal(new[] { "К-2" }, resolved);
                var card = Assert.Single(confirmations.Requests);
                Assert.Equal("Модуль «Коллизии»: пометить решённой", card.Title);
                Assert.Equal(new[] { "К-2" }, card.Lines);
            }
            finally
            {
                ChatToolSources.Unregister(id);
            }
        }

        [Fact]
        public async Task A_rejected_card_means_the_module_never_runs_the_write()
        {
            var id = NewId();
            var resolved = new List<string>();
            var confirmations = new FakeConfirmations { Decision = ConfirmationDecision.Rejected };
            try
            {
                ChatToolSources.Register(Clashes(id, resolved));
                var tools = SourceTools.Create(Found(id), new WriteModeSwitch(WriteMode.ReadWrite), confirmations);

                var result = await tools.CallAsync(id + "_resolve", new JObject { ["id"] = "К-1" }, CancellationToken.None);

                Assert.True(result.IsDeclined);
                Assert.Empty(resolved);
            }
            finally
            {
                ChatToolSources.Unregister(id);
            }
        }

        [Fact]
        public async Task Read_only_mode_hides_the_write_tool_of_a_module_and_refuses_it()
        {
            var id = NewId();
            var resolved = new List<string>();
            try
            {
                ChatToolSources.Register(Clashes(id, resolved));
                var tools = SourceTools.Create(Found(id), new WriteModeSwitch(WriteMode.ReadOnly), new FakeConfirmations());

                var result = await tools.CallAsync(id + "_resolve", new JObject { ["id"] = "К-1" }, CancellationToken.None);

                Assert.DoesNotContain(tools.ListTools(), t => t.Name == id + "_resolve");
                Assert.True(result.IsError);
                Assert.Empty(resolved);
            }
            finally
            {
                ChatToolSources.Unregister(id);
            }
        }

        [Fact]
        public async Task A_polite_failure_and_a_crash_in_the_module_reach_the_model_as_error_results()
        {
            var id = NewId();
            try
            {
                ChatToolSources.Register(new Module
                {
                    Id = id,
                    Describe = tools => tools
                        .Read("polite", "x", NoArgs, (args, ct) => throw new ToolFailure("Нет такого номера"))
                        .Read("crash", "x", NoArgs, (args, ct) => throw new InvalidOperationException(new string('я', 800))),
                });
                var tools = SourceTools.Create(Found(id), new WriteModeSwitch(), new FakeConfirmations());

                var polite = await tools.CallAsync(id + "_polite", new JObject(), CancellationToken.None);
                var crash = await tools.CallAsync(id + "_crash", new JObject(), CancellationToken.None);

                Assert.True(polite.IsError);
                Assert.Contains("Нет такого номера", polite.Text);
                Assert.True(crash.IsError);
                Assert.Contains("InvalidOperationException", crash.Text);
                Assert.True(crash.Text.Length < 600);
            }
            finally
            {
                ChatToolSources.Unregister(id);
            }
        }

        [Fact]
        public async Task Stopping_the_chat_reaches_the_module_through_the_link()
        {
            var id = NewId();
            var started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var seen = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                ChatToolSources.Register(new Module
                {
                    Id = id,
                    Describe = tools => tools.Read("wait", "x", NoArgs, async (args, ct) =>
                    {
                        ct.Register(() => seen.TrySetResult(true));
                        started.TrySetResult(true);
                        await Task.Delay(Timeout.Infinite, ct);
                        return null;
                    }),
                });
                var tools = SourceTools.Create(Found(id), new WriteModeSwitch(), new FakeConfirmations());
                using (var stop = new CancellationTokenSource())
                {
                    var call = tools.CallAsync(id + "_wait", new JObject(), stop.Token);
                    Assert.True(await Task.WhenAny(started.Task, Task.Delay(20000)) == started.Task, "модуль не запустился");
                    stop.Cancel();

                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
                    Assert.True(await Task.WhenAny(seen.Task, Task.Delay(20000)) == seen.Task, "модуль не получил отмену");
                }
            }
            finally
            {
                ChatToolSources.Unregister(id);
            }
        }

        [Fact]
        public void Unpublishing_removes_the_source_and_publishing_again_replaces_it()
        {
            var id = NewId();
            try
            {
                ChatToolSources.Register(new Module { Id = id, Title = "Первая версия" });
                Assert.Equal("Первая версия", Found(id).Title);

                ChatToolSources.Register(new Module { Id = id, Title = "Вторая версия" });
                Assert.Equal("Вторая версия", Found(id).Title);

                Assert.True(ChatToolSources.Unregister(id));
                Assert.False(ChatToolSources.Unregister(id));
                Assert.Null(Found(id));
            }
            finally
            {
                ChatToolSources.Unregister(id);
            }
        }

        [Fact]
        public void Publishing_refuses_an_invalid_id_or_a_missing_title()
        {
            Assert.Throws<ArgumentNullException>(() => ChatToolSources.Register(null));
            Assert.Throws<ArgumentException>(() => ChatToolSources.Register(new Module { Id = "Bad Id" }));
            Assert.Throws<ArgumentException>(() => ChatToolSources.Register(new Module { Id = NewId(), Title = " " }));
        }

        [Fact]
        public void A_published_source_is_wrapped_once_and_asked_for_its_tools_once_per_conversation()
        {
            var id = NewId();
            var module = Clashes(id);
            try
            {
                ChatToolSources.Register(module);

                var first = Found(id);
                var second = Found(id);
                SourceTools.Create(first, new WriteModeSwitch(), new FakeConfirmations());

                Assert.Same(first, second);
                Assert.Equal(1, module.DescribeCalls);
            }
            finally
            {
                ChatToolSources.Unregister(id);
            }
        }

        // ---- чужой модуль: только строки, ни одного типа чата ----

        private static ConcurrentDictionary<string, Func<string, CancellationToken, Task<string>>> Table()
        {
            lock (AppDomain.CurrentDomain)
            {
                var table = AppDomain.CurrentDomain.GetData(SharedToolSources.DomainKey) as ConcurrentDictionary<string, Func<string, CancellationToken, Task<string>>>;
                if (table == null)
                {
                    table = new ConcurrentDictionary<string, Func<string, CancellationToken, Task<string>>>(StringComparer.Ordinal);
                    AppDomain.CurrentDomain.SetData(SharedToolSources.DomainKey, table);
                }
                return table;
            }
        }

        [Fact]
        public async Task A_module_that_knows_only_the_wire_format_works_without_any_chat_type()
        {
            var id = NewId();
            var calls = new List<string>();
            Table()[id] = (request, ct) =>
            {
                calls.Add(request);
                var message = JObject.Parse(request);
                switch ((string)message["op"])
                {
                    case "describe":
                        return Task.FromResult("{\"protocol\":1,\"id\":\"" + id + "\",\"title\":\"Чужой модуль\",\"description\":\"Пишет без общей сборки.\"}");
                    case "tools":
                        return Task.FromResult("{\"tools\":[{\"name\":\"echo\",\"description\":\"Эхо\",\"schema\":{\"type\":\"object\",\"properties\":{\"text\":{\"type\":\"string\"}}},\"write\":false}]}");
                    case "call":
                        return Task.FromResult("{\"text\":\"эхо: " + (string)message["arguments"]["text"] + "\"}");
                    default:
                        return Task.FromResult("{\"exception\":\"BadRequest\",\"message\":\"?\"}");
                }
            };
            try
            {
                var found = Found(id);
                var tools = SourceTools.Create(found, new WriteModeSwitch(), new FakeConfirmations());
                var result = await tools.CallAsync(id + "_echo", new JObject { ["text"] = "раз" }, CancellationToken.None);

                Assert.Equal("Чужой модуль", found.Title);
                Assert.Equal("эхо: раз", result.Text);
                Assert.Equal("call", (string)JObject.Parse(calls.Last())["op"]);
            }
            finally
            {
                Table().TryRemove(id, out _);
            }
        }

        [Fact]
        public void A_module_that_answers_with_garbage_is_skipped_and_asked_again_only_after_the_pause()
        {
            var id = NewId();
            var asked = 0;
            Table()[id] = (request, ct) =>
            {
                Interlocked.Increment(ref asked);
                return Task.FromResult("это не JSON");
            };
            var pause = SharedToolSources.RetryAfterFailure;
            try
            {
                Assert.Null(Found(id));
                Assert.Null(Found(id));
                Assert.Equal(1, asked);

                SharedToolSources.RetryAfterFailure = TimeSpan.Zero;
                Assert.Null(Found(id));
                Assert.Equal(2, asked);
            }
            finally
            {
                SharedToolSources.RetryAfterFailure = pause;
                Table().TryRemove(id, out _);
            }
        }

        [Fact]
        public void A_module_that_never_answers_is_skipped_after_the_setup_timeout()
        {
            var id = NewId();
            var timeout = SharedToolSources.SetupTimeout;
            var never = new TaskCompletionSource<string>();
            Table()[id] = (request, ct) => never.Task;
            try
            {
                SharedToolSources.SetupTimeout = TimeSpan.FromMilliseconds(200);

                Assert.Null(Found(id));
            }
            finally
            {
                SharedToolSources.SetupTimeout = timeout;
                never.TrySetResult("{}");
                Table().TryRemove(id, out _);
            }
        }

        [Fact]
        public void A_broken_neighbour_does_not_hide_a_good_module()
        {
            var bad = NewId();
            var good = NewId();
            Table()[bad] = (request, ct) => throw new InvalidOperationException("упал");
            try
            {
                ChatToolSources.Register(Clashes(good));

                var ids = new ChatToolSourceRegistry(includeShared: true).Sources.Select(s => s.Id).ToList();

                Assert.Contains(good, ids);
                Assert.DoesNotContain(bad, ids);
            }
            finally
            {
                ChatToolSources.Unregister(good);
                Table().TryRemove(bad, out _);
            }
        }

        [Fact]
        public async Task A_call_that_arrives_before_the_tool_list_makes_the_module_describe_itself_first()
        {
            var id = NewId();
            try
            {
                ChatToolSources.Register(Clashes(id));
                var handler = Table()[id];

                var raw = await handler(new JObject { ["op"] = "call", ["tool"] = "text", ["arguments"] = new JObject() }.ToString(), CancellationToken.None);
                var unknown = await handler(new JObject { ["op"] = "call", ["tool"] = "nope", ["arguments"] = new JObject() }.ToString(), CancellationToken.None);

                Assert.Equal("просто текст", (string)JObject.Parse(raw)["text"]);
                Assert.Contains("нет", (string)JObject.Parse(unknown)["failure"]);
            }
            finally
            {
                ChatToolSources.Unregister(id);
            }
        }

        [Fact]
        public void The_link_is_a_plain_dictionary_of_string_handlers_so_that_it_survives_any_load_order()
        {
            var id = NewId();
            try
            {
                ChatToolSources.Register(Clashes(id));

                var data = AppDomain.CurrentDomain.GetData("NetIntelligentChat.ToolSources.v1");

                var table = Assert.IsType<ConcurrentDictionary<string, Func<string, CancellationToken, Task<string>>>>(data);
                Assert.True(table.ContainsKey(id));
            }
            finally
            {
                ChatToolSources.Unregister(id);
            }
        }

        [Fact]
        public void A_published_source_reaches_the_module_of_the_chat_only_when_the_user_switches_it_on()
        {
            var id = NewId();
            var module = Clashes(id);
            try
            {
                ChatToolSources.Register(module);
                var chat = new ToolSourcesModule(new ChatToolSourceRegistry(includeShared: true));
                var off = new ToolModuleContext
                {
                    Settings = new ChatSettings(),
                    Confirmations = new FakeConfirmations(),
                    Mode = new WriteModeSwitch(WriteMode.ReadOnly),
                    Log = (n, d) => { },
                    Providers = new List<NetIntelligentChat.Core.Mcp.IMcpToolProvider>(),
                    Owned = new List<NetIntelligentChat.Core.Mcp.IMcpToolProvider>(),
                    Capabilities = new NetIntelligentChat.Core.Chat.PromptCapabilities(),
                };
                chat.ContributeTools(off);
                Assert.Empty(off.Providers);
                Assert.Equal(0, module.DescribeCalls);

                var settings = new ChatSettings();
                settings.ToolGroups[ChatSettings.ToolSourceKey(id)] = true;
                var on = new ToolModuleContext
                {
                    Settings = settings,
                    Confirmations = new FakeConfirmations(),
                    Mode = new WriteModeSwitch(WriteMode.ReadOnly),
                    Log = (n, d) => { },
                    Providers = new List<NetIntelligentChat.Core.Mcp.IMcpToolProvider>(),
                    Owned = new List<NetIntelligentChat.Core.Mcp.IMcpToolProvider>(),
                    Capabilities = new NetIntelligentChat.Core.Chat.PromptCapabilities(),
                };
                chat.ContributeTools(on);

                Assert.Single(on.Providers);
                Assert.Contains(id + "_", Assert.Single(on.Capabilities.ToolSources));
            }
            finally
            {
                ChatToolSources.Unregister(id);
            }
        }
    }
}
