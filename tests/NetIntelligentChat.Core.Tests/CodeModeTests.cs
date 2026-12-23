using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Tools;
using Xunit;

namespace NetIntelligentChat.Core.Tests
{
    public sealed class CodeModeTests
    {
        private static (CodeModeToolProvider Gateway, ToolSet Source, FakeConfirmations Confirmations, WriteModeSwitch Mode, List<string> Writes) Create(
            CodeModeOptions options = null, WriteMode mode = WriteMode.ReadWrite)
        {
            var confirmations = new FakeConfirmations();
            var writeMode = new WriteModeSwitch(mode);
            var writes = new List<string>();
            var source = new ToolSet(writeMode, confirmations)
                .Read("sum_numbers", "Sums an array of numbers. Example tool for searching.",
                    ToolArgs.Schema(new JObject
                    {
                        ["numbers"] = new JObject
                        {
                            ["type"] = "array",
                            ["items"] = new JObject { ["type"] = "number" },
                            ["description"] = "Numbers to sum",
                        },
                    }, "numbers"),
                    async (args, ct) =>
                    {
                        await Task.Delay(5, ct).ConfigureAwait(false);
                        var sum = ((JArray)args["numbers"]).Sum(v => (double)v);
                        return new JObject { ["sum"] = sum, ["count"] = ((JArray)args["numbers"]).Count };
                    })
                .Read("get_text", "Returns plain text value", ToolArgs.Schema(new JObject()), (args, ct) => Task.FromResult<object>("plain text"))
                .Write("set_note", "Sets a note",
                    ToolArgs.Schema(new JObject { ["text"] = ToolArgs.Str("The note") }, "text"),
                    args => new ConfirmationRequest { Title = "Set note", Lines = new[] { "text: " + (string)args["text"] } },
                    (args, ct) =>
                    {
                        writes.Add((string)args["text"]);
                        return Task.FromResult<object>(new JObject { ["saved"] = (string)args["text"] });
                    });
            return (new CodeModeToolProvider(source, options), source, confirmations, writeMode, writes);
        }

        private static JObject Args(string code) => new JObject { ["code"] = code };

        [Fact]
        public async Task Wait_helpers_poll_reads_and_return_the_first_truthy_value()
        {
            var rig = Create();
            var discovery = await rig.Gateway.CallAsync("search", Args("typeof sleep + ':' + typeof waitFor"), CancellationToken.None);
            Assert.Equal("undefined:undefined", discovery.Text);
            Assert.Contains("await sleep", rig.Gateway.PromptNotes());
            Assert.Contains("waitFor", rig.Gateway.ListTools().Single(t => t.Name == "execute").Description);
            var result = await rig.Gateway.CallAsync("execute", Args(@"
                await sleep(5);
                let n = 0;
                return await waitFor(async () => {
                    const r = await tools.sum_numbers({numbers:[++n]});
                    return r.sum > 1 && r.sum;
                }, {interval:250, timeout:5000});"), CancellationToken.None);
            Assert.Equal("2", result.Text);
        }

        [Theory]
        [InlineData("sleep(-1)", "sleep expects")]
        [InlineData("sleep(30001)", "sleep expects")]
        [InlineData("sleep('1')", "sleep expects")]
        [InlineData("sleep(1.5)", "sleep expects")]
        [InlineData("sleep(NaN)", "sleep expects")]
        [InlineData("waitFor(1)", "predicate")]
        [InlineData("waitFor(()=>true, {interval:249})", "interval")]
        [InlineData("waitFor(()=>true, {timeout:60001})", "timeout")]
        [InlineData("waitFor(()=>false, {timeout:25})", "timed out")]
        [InlineData("waitFor(async()=>{await sleep(50); return true}, {timeout:20})", "timed out")]
        [InlineData("Promise.all([sleep(30000),sleep(30000),sleep(1)])", "wait budget")]
        public async Task Invalid_or_over_budget_waits_fail(string code, string message)
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var result = await Create().Gateway.CallAsync("execute", Args(code), limit.Token);
            Assert.True(result.IsError);
            Assert.Contains(message, result.Text);
        }

        [Fact]
        public async Task Stop_cancels_pending_sleep_and_an_unawaited_delay_is_drained()
        {
            var rig = Create();
            using var stop = new CancellationTokenSource();
            var waiting = rig.Gateway.CallAsync("execute", Args("await sleep(30000); return tools.set_note({text:'late'});"), stop.Token);
            Assert.False(waiting.IsCompleted);
            stop.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.WaitAsync(TimeSpan.FromSeconds(3)));
            var next = await rig.Gateway.CallAsync("execute", Args("sleep(30000); return 7;"), CancellationToken.None)
                .WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal("7", next.Text);
            Assert.Empty(rig.Confirmations.Requests);
        }

        [Fact]
        public async Task Wait_does_not_repeat_a_declined_call()
        {
            var rig = Create();
            rig.Confirmations.Decision = ConfirmationDecision.Rejected;
            var result = await rig.Gateway.CallAsync("execute", Args("waitFor(() => tools.set_note({text:'x'}))"), CancellationToken.None);
            Assert.True(result.IsDeclined, result.Text);
            Assert.Single(rig.Confirmations.Requests);
            Assert.Empty(rig.Writes);
        }

        [Fact]
        public async Task Large_json_integer_tokens_keep_their_digits()
        {
            var rig = Create();
            rig.Source.Read("ids", "Identifiers", ToolArgs.Schema(new JObject()), (args, ct) =>
                Task.FromResult<object>(new JArray(9007199254740991L, 9007199254740993L, new JObject { ["id"] = long.MinValue }, 1.25)));
            var answer = await rig.Gateway.CallAsync("execute", Args("tools.ids({})"), CancellationToken.None);
            Assert.Equal(@"[9007199254740991,""9007199254740993"",{""id"":""-9223372036854775808""},1.25]", answer.Text);
        }

        [Fact]
        public async Task Gateway_exposes_only_search_and_execute_and_follows_write_mode()
        {
            var rig = Create();
            var names = rig.Gateway.ListTools().Select(t => t.Name).ToArray();
            Assert.Equal(new[] { "search", "execute" }, names);
            Assert.True(rig.Gateway.ListTools().Single(t => t.Name == "search").ReadOnly);
            Assert.False(rig.Gateway.ListTools().Single(t => t.Name == "execute").ReadOnly);

            rig.Mode.Set(WriteMode.ReadOnly);
            var readOnlyTools = rig.Gateway.ListTools();
            Assert.Equal(2, readOnlyTools.Count);
            Assert.True(readOnlyTools.Single(t => t.Name == "execute").ReadOnly);

            var refused = await rig.Gateway.CallAsync("execute", Args("async () => await tools.call('set_note', { text: 'x' })"), CancellationToken.None);
            Assert.True(refused.IsError);
            Assert.Contains("Unknown or unavailable tool", refused.Text);
            Assert.Empty(rig.Writes);
            Assert.Empty(rig.Confirmations.Requests);
        }

        [Fact]
        public async Task Catalog_alias_respects_visibility_and_never_replaces_a_registered_tool()
        {
            var rig = Create(mode: WriteMode.ReadOnly);
            var result = await rig.Gateway.CallAsync("execute",
                Args("const a = await tools.search({query:'sum_numbers',limit:1}); return [a[0].name,describe('set_note')];"),
                CancellationToken.None);
            Assert.Equal("[\"sum_numbers\",null]", result.Text);
            var batch = await rig.Gateway.CallAsync("execute",
                Args("return (await tools.describe(['sum_numbers','set_note'])).map(t => t?.name);"), CancellationToken.None);
            Assert.Equal("[\"sum_numbers\",null]", batch.Text);
            var call = await rig.Gateway.CallAsync("execute",
                Args("const d=await tools.call('describe',{names:['sum_numbers','get_text']}); return d.map(t=>t.name);"), CancellationToken.None);
            Assert.Equal("[\"sum_numbers\",\"get_text\"]", call.Text);
            rig.Source.Read("describe", "Host describe", ToolArgs.Schema(new JObject()),
                (a, ct) => Task.FromResult<object>(new { fromHost = true }));
            var custom = await rig.Gateway.CallAsync("execute", Args("return (await tools.call('describe',{})).fromHost;"), CancellationToken.None);
            Assert.Equal("true", custom.Text);
            rig.Source.Read("search", "Host search", ToolArgs.Schema(new JObject()),
                (a, ct) => Task.FromResult<object>(new { fromHost = true }));
            var host = await rig.Gateway.CallAsync("execute", Args("async () => (await tools.search({})).fromHost"), CancellationToken.None);
            Assert.Equal("true", host.Text);
        }

        [Fact]
        public async Task Search_code_discovers_names_summaries_signatures_and_schema()
        {
            var rig = Create();
            var listed = await rig.Gateway.CallAsync("search", Args("async () => search('numbers')"), CancellationToken.None);
            Assert.False(listed.IsError, listed.Text);
            var rows = JArray.Parse(listed.Text);
            var match = rows.OfType<JObject>().Single(r => (string)r["name"] == "sum_numbers");
            Assert.True((bool)match["readOnly"]);
            Assert.Contains("Sums an array", (string)match["summary"]);

            var described = await rig.Gateway.CallAsync("search",
                Args("async () => { const d = describe('sum_numbers'); return { name: d.name, signature: d.signature, required: d.inputSchema.required }; }"), CancellationToken.None);
            Assert.False(described.IsError, described.Text);
            var json = JObject.Parse(described.Text);
            Assert.Equal("sum_numbers", (string)json["name"]);
            Assert.Contains("sum_numbers(numbers: Array<number>): Promise<unknown>", (string)json["signature"]);
            Assert.Equal("numbers", (string)json["required"][0]);

            var missing = await rig.Gateway.CallAsync("search", Args("async () => [describe('no_such_tool'), search('no_such_tool')]"), CancellationToken.None);
            Assert.False(missing.IsError, missing.Text);
            var missingJson = JArray.Parse(missing.Text);
            Assert.Equal(JTokenType.Null, missingJson[0].Type);
            Assert.Empty((JArray)missingJson[1]);
        }

        [Theory]
        [InlineData("search")]
        [InlineData("execute")]
        public async Task Discovery_lists_arguments_and_batches_schemas_in_request_order(string op)
        {
            var rig = Create(mode: WriteMode.ReadOnly);
            var result = await rig.Gateway.CallAsync(op, Args(
                "async () => [search('SumNumbers', 1), describe(['get_text', 'missing', 'set_note', 'sum_numbers', 'get_text'])]"), CancellationToken.None);
            Assert.False(result.IsError, result.Text);
            var json = JArray.Parse(result.Text);
            Assert.Equal("numbers: Array<number>", (string)json[0][0]["args"]);
            Assert.Null(json[0][0]["inputSchema"]);
            Assert.Equal("get_text", (string)json[1][0]["name"]);
            Assert.Equal(JTokenType.Null, json[1][1].Type);
            Assert.Equal(JTokenType.Null, json[1][2].Type);
            Assert.Equal("numbers", (string)json[1][3]["inputSchema"]["required"][0]);
            Assert.True(JToken.DeepEquals(json[1][0], json[1][4]));
            Assert.Empty(rig.Writes);
            rig.Mode.Set(WriteMode.ReadWrite);
            var write = await rig.Gateway.CallAsync(op, Args("async () => describe(['set_note'])[0].readOnly"), CancellationToken.None);
            Assert.Equal("false", write.Text);
        }

        [Fact]
        public async Task Exact_name_wins_and_large_batches_are_rejected()
        {
            var source = new ToolSet(new WriteModeSwitch(), new FakeConfirmations());
            foreach (var name in new[] { "GetObjects", "get_object", "GetObject" })
                source.Read(name, "GetObject", ToolArgs.Schema(new JObject { ["id"] = ToolArgs.Str("GUID"), ["brief"] = new JObject { ["type"] = "boolean" } }, "id"),
                    (args, ct) => Task.FromResult<object>(null));
            using var gateway = source.UseCodeMode();
            var result = await gateway.CallAsync("search", Args("async () => search('GetObject', 1)"), CancellationToken.None);
            var row = JArray.Parse(result.Text).Single();
            Assert.Equal("GetObject", (string)row["name"]);
            Assert.Equal("id: string, brief?: boolean", (string)row["args"]);
            var batch = await gateway.CallAsync("search", Args("async () => describe(Array(101).fill('GetObject'))"), CancellationToken.None);
            Assert.True(batch.IsError);
            Assert.Contains("at most 100", batch.Text);
        }

        [Fact]
        public async Task Execute_calls_tools_asynchronously_and_returns_compact_json()
        {
            var rig = Create();
            var result = await rig.Gateway.CallAsync("execute",
                Args("async () => { const a = await tools.sum_numbers({ numbers: [1, 2, 3] }); const b = await tools.sum_numbers({ numbers: [10, 20] }); return { a: a.sum + a.count, b: b.sum, nested: { ok: true } }; }"),
                CancellationToken.None);
            Assert.False(result.IsError, result.Text);
            var json = JObject.Parse(result.Text);
            Assert.Equal(9, (int)json["a"]);
            Assert.Equal(30, (int)json["b"]);
            Assert.True((bool)json["nested"]["ok"]);
        }

        [Fact]
        public async Task Execute_returns_plain_strings_and_handles_arrays_and_loops()
        {
            var rig = Create();
            var text = await rig.Gateway.CallAsync("execute", Args("async () => await tools.get_text({})"), CancellationToken.None);
            Assert.False(text.IsError, text.Text);
            Assert.Equal("plain text", text.Text);

            var looped = await rig.Gateway.CallAsync("execute",
                Args("async () => { const totals = []; for (let i = 1; i <= 4; i++) { const r = await tools.sum_numbers({ numbers: [i, i] }); totals.push(r.sum); } return totals; }"),
                CancellationToken.None);
            Assert.False(looped.IsError, looped.Text);
            Assert.Equal(new[] { 2, 4, 6, 8 }, JArray.Parse(looped.Text).Select(v => (int)v).ToArray());
        }

        [Theory]
        [InlineData("let skip = 0; while (skip < 3) skip++; return skip;")]
        [InlineData("// page\nvar n = 3; return n;")]
        [InlineData("for (let i=0; i<1; i++) { return 3; }")]
        [InlineData("(await tools.sum_numbers({numbers:[1,2]})).sum")]
        [InlineData("async () => { return 3; };")]
        public async Task Expressions_and_statement_bodies_are_parsed_before_execution(string script)
        {
            var rig = Create();
            var result = await rig.Gateway.CallAsync("execute", Args(script), CancellationToken.None);
            Assert.False(result.IsError, result.Text);
            Assert.Equal("3", result.Text);
        }

        [Fact]
        public async Task Statement_bodies_run_in_the_same_sandbox_and_never_retry_writes()
        {
            var rig = Create();
            var schema = await rig.Gateway.CallAsync("search", Args(" return describe('get_text').name;"), CancellationToken.None);
            Assert.Equal("get_text", schema.Text);
            var sum = await rig.Gateway.CallAsync("execute",
                Args("  const r = await tools.sum_numbers({numbers:[3,4]}); return r.sum; // total"), CancellationToken.None);
            Assert.Equal("7", sum.Text);

            var invalid = await rig.Gateway.CallAsync("execute", Args("const bad = ;"), CancellationToken.None);
            Assert.True(invalid.IsError);
            var failed = await rig.Gateway.CallAsync("execute",
                Args("const saved = await tools.set_note({text:'once'}); throw new Error('stop');"), CancellationToken.None);
            Assert.True(failed.IsError);
            Assert.Single(rig.Confirmations.Requests);
            Assert.Equal(new[] { "once" }, rig.Writes);
        }

        [Fact]
        public async Task Execute_keeps_confirmation_card_and_reports_decline()
        {
            var rig = Create();
            var ok = await rig.Gateway.CallAsync("execute", Args("async () => await tools.set_note({ text: 'hello' })"), CancellationToken.None);
            Assert.False(ok.IsError, ok.Text);
            Assert.Single(rig.Confirmations.Requests);
            Assert.Contains("text: hello", rig.Confirmations.Requests[0].Lines[0]);
            Assert.Equal(new[] { "hello" }, rig.Writes);
            Assert.Equal("hello", (string)JObject.Parse(ok.Text)["saved"]);

            rig.Confirmations.Decision = ConfirmationDecision.Rejected;
            var declined = await rig.Gateway.CallAsync("execute", Args("async () => await tools.set_note({ text: 'no' })"), CancellationToken.None);
            Assert.True(declined.IsError);
            Assert.True(declined.IsDeclined);
            Assert.Contains("did not confirm", declined.Text);
            Assert.Equal(new[] { "hello" }, rig.Writes);
        }

        [Fact]
        public async Task Execute_can_catch_tool_errors_and_missing_tools_fail_cleanly()
        {
            var rig = Create();
            var caught = await rig.Gateway.CallAsync("execute",
                Args("async () => { try { await tools.call('nope', {}); return 'bad'; } catch (err) { return { caught: err.message }; } }"),
                CancellationToken.None);
            Assert.False(caught.IsError, caught.Text);
            Assert.Contains("Unknown or unavailable tool", (string)JObject.Parse(caught.Text)["caught"]);

            var missing = await rig.Gateway.CallAsync("execute", Args("async () => await tools.call('nope', {})"), CancellationToken.None);
            Assert.True(missing.IsError);
            Assert.Contains("Unknown or unavailable tool", missing.Text);
        }

        [Fact]
        public async Task Execute_sandbox_has_no_eval_filesystem_network_or_host_bindings()
        {
            var rig = Create(new CodeModeOptions { MaxStatements = 2000 });
            var probe = await rig.Gateway.CallAsync("execute",
                Args("async () => ({ tools: typeof tools, fetch: typeof fetch, require: typeof require, process: typeof process, evalType: typeof eval, rawInvoke: typeof __invoke, rawSearch: typeof __search })"),
                CancellationToken.None);
            Assert.False(probe.IsError, probe.Text);
            var json = JObject.Parse(probe.Text);
            Assert.Equal("object", (string)json["tools"]);
            Assert.Equal("undefined", (string)json["fetch"]);
            Assert.Equal("undefined", (string)json["require"]);
            Assert.Equal("undefined", (string)json["process"]);
            Assert.Equal("function", (string)json["evalType"]);
            Assert.Equal("undefined", (string)json["rawInvoke"]);
            Assert.Equal("undefined", (string)json["rawSearch"]);

            var evalAttempt = await rig.Gateway.CallAsync("execute", Args("async () => eval('1 + 1')"), CancellationToken.None);
            Assert.True(evalAttempt.IsError);

            var functionAttempt = await rig.Gateway.CallAsync("execute", Args("async () => (new Function('return 1'))()"), CancellationToken.None);
            Assert.True(functionAttempt.IsError);

            var systemProbe = await rig.Gateway.CallAsync("execute", Args("async () => typeof System"), CancellationToken.None);
            Assert.Equal("undefined", systemProbe.Text);

            var loop = await rig.Gateway.CallAsync("execute", Args("async () => { while (true) {} }"), CancellationToken.None);
            Assert.True(loop.IsError);
            Assert.Contains("Code Mode execute failed", loop.Text);
        }

        [Fact]
        public async Task Execute_enforces_call_budget_and_truncates_large_results()
        {
            var rig = Create(new CodeModeOptions { MaxToolCalls = 2, MaxResultChars = 40 });
            var budget = await rig.Gateway.CallAsync("execute",
                Args("async () => { await tools.sum_numbers({ numbers: [1] }); await tools.sum_numbers({ numbers: [2] }); return await tools.sum_numbers({ numbers: [3] }); }"),
                CancellationToken.None);
            Assert.True(budget.IsError);
            Assert.Contains("budget exceeded", budget.Text);

            var longText = await rig.Gateway.CallAsync("execute", Args("async () => 'x'.repeat(200)"), CancellationToken.None);
            Assert.False(longText.IsError, longText.Text);
            Assert.Contains("truncated", longText.Text);
            Assert.True(longText.Text.Length < 120);
        }

        [Fact]
        public async Task Execute_returns_tool_images_with_final_result()
        {
            var gateway = new CodeModeToolProvider(new ImageToolProvider());
            var result = await gateway.CallAsync("execute", Args("async () => await tools.get_image({})"), CancellationToken.None);
            Assert.False(result.IsError, result.Text);
            Assert.Single(result.Images);
            Assert.Equal("image/png", result.Images[0].MimeType);
        }

        [Fact]
        public async Task Search_and_execute_work_over_mcp_server_with_only_two_tools()
        {
            var rig = Create();
            var server = new McpServer(rig.Gateway, "test", "1.0", "Code Mode test", false);
            var init = await server.HandleRequestAsync("initialize", new JObject { ["protocolVersion"] = "2025-06-18" }, CancellationToken.None);
            Assert.Equal("test", (string)init["serverInfo"]["name"]);

            var list = await server.HandleRequestAsync("tools/list", new JObject(), CancellationToken.None);
            var names = ((JArray)list["tools"]).Select(t => (string)t["name"]).ToArray();
            Assert.Equal(new[] { "search", "execute" }, names);

            var called = await server.HandleRequestAsync("tools/call", new JObject
            {
                ["name"] = "execute",
                ["arguments"] = Args("async () => { await sleep(1); const r = await waitFor(() => tools.sum_numbers({ numbers: [4, 5] })); return { sum: r.sum }; }"),
            }, CancellationToken.None);
            Assert.True(called["isError"] == null || !(bool)called["isError"]);
            Assert.Contains("9", (string)((JArray)called["content"])[0]["text"]);
        }

        private sealed class SessionProbe : IToolSession, IPromptNoteSource
        {
            public int ListCalls;
            public int Starts;
            public int Disposals;
            public bool Broken;
            public event EventHandler ToolsChanged;
            public int Subscriptions => ToolsChanged?.GetInvocationList().Length ?? 0;

            public Task InitializeAsync(CancellationToken cancellation)
            {
                Starts++;
                ToolsChanged?.Invoke(this, EventArgs.Empty);
                return Task.CompletedTask;
            }

            public void Dispose() => Disposals++;
            public string PromptNotes() => Starts == 0 ? null : "Connected extension";

            public IReadOnlyList<McpToolDefinition> ListTools()
            {
                ListCalls++;
                if (Broken)
                    throw new InvalidOperationException("Catalog unavailable");
                return Array.Empty<McpToolDefinition>();
            }

            public Task<McpToolResult> CallAsync(string name, JObject arguments, CancellationToken cancellation) =>
                throw new InvalidOperationException("No tools available");
        }

        [Fact]
        public async Task Conversation_releases_subscriptions_and_owns_only_its_extensions()
        {
            var host = new SessionProbe();
            var extension = new SessionProbe();
            var session = new CompositeToolProvider(new[] { host, extension }, new[] { extension });
            var gateway = session.UseCodeMode();
            var changes = 0;
            gateway.ToolsChanged += (_, _) => changes++;
            await gateway.InitializeAsync(CancellationToken.None);

            Assert.Equal(1, changes);
            Assert.Equal(1, extension.Starts);
            Assert.Equal(0, host.Starts);
            Assert.Contains("Connected extension", gateway.PromptNotes());
            gateway.ListTools();
            Assert.Equal(1, host.ListCalls);
            Assert.Equal(1, extension.ListCalls);
            gateway.Dispose();
            gateway.Dispose();
            Assert.Equal(0, host.Subscriptions);
            Assert.Equal(0, extension.Subscriptions);
            Assert.Equal(0, host.Disposals);
            Assert.Equal(1, extension.Disposals);
        }

        [Fact]
        public async Task Catalog_errors_are_distinct_from_a_valid_empty_result()
        {
            var source = new SessionProbe { Broken = true };
            using (var gateway = source.UseCodeMode())
            {
                Assert.Throws<InvalidOperationException>(() => gateway.ListTools());
                foreach (var op in new[] { "search", "execute" })
                {
                    var failed = await gateway.CallAsync(op, Args("async () => search('')"), CancellationToken.None);
                    Assert.True(failed.IsError);
                    Assert.Contains("Catalog unavailable", failed.Text);
                }
                source.Broken = false;
                var empty = await gateway.CallAsync("search", Args("async () => search('')"), CancellationToken.None);
                Assert.False(empty.IsError, empty.Text);
                Assert.Equal("[]", empty.Text);
            }
            Assert.Equal(0, source.Subscriptions);
        }

        [Fact]
        public async Task Oversized_tool_json_is_never_returned_as_partial_text()
        {
            var rig = Create(new CodeModeOptions { MaxToolResultChars = 16 });
            var result = await rig.Gateway.CallAsync("execute",
                Args("async () => typeof (await tools.sum_numbers({ numbers: [1,2] }))"), CancellationToken.None);
            Assert.True(result.IsError);
            Assert.Contains("exceeds 16", result.Text);
            var recovered = await rig.Gateway.CallAsync("execute",
                Args("async () => { try { await tools.sum_numbers({numbers:[2]}); } catch (e) { return await tools.get_text({}); } }"),
                CancellationToken.None);
            Assert.Equal("plain text", recovered.Text);
        }

        [Theory]
        [InlineData("search")]
        [InlineData("execute")]
        public async Task Final_json_fits_exactly_or_fails_without_truncation(string op)
        {
            var rig = Create(new CodeModeOptions { MaxResultChars = 5 });
            var exact = await rig.Gateway.CallAsync(op, Args("async () => [123]"), CancellationToken.None);
            Assert.Equal("[123]", exact.Text);
            var large = await rig.Gateway.CallAsync(op, Args("async () => [1234]"), CancellationToken.None);
            Assert.True(large.IsError);
            Assert.Contains("JSON result exceeds 5", large.Text);
            var text = await rig.Gateway.CallAsync(op, Args("async () => 'abcdef'"), CancellationToken.None);
            Assert.False(text.IsError);
            Assert.StartsWith("abcde", text.Text);
            Assert.Contains("of 6 characters", text.Text);
        }

        [Fact]
        public async Task Caught_decline_does_not_reclassify_a_later_script_error()
        {
            var rig = Create();
            rig.Confirmations.Decision = ConfirmationDecision.Rejected;
            var result = await rig.Gateway.CallAsync("execute",
                Args("async () => { try { await tools.set_note({text:'x'}); } catch (e) { if (e.declined) throw new Error('later failure'); } }"),
                CancellationToken.None);
            Assert.True(result.IsError);
            Assert.False(result.IsDeclined);
            Assert.Contains("later failure", result.Text);
        }

        private sealed class ImageToolProvider : IMcpToolProvider
        {
            public event EventHandler ToolsChanged { add { } remove { } }

            public IReadOnlyList<McpToolDefinition> ListTools() => new[]
            {
                new McpToolDefinition("get_image", "Returns an image", ToolArgs.Schema(new JObject()), true),
            };

            public Task<McpToolResult> CallAsync(string name, JObject arguments, CancellationToken cancellation) =>
                Task.FromResult(McpToolResult.OkWithImages(new JObject { ["ok"] = true }, new[] { new ToolImage("image/png", new byte[] { 1, 2, 3 }, "test image") }));
        }

        [Fact]
        public async Task Execute_allows_statements_after_a_slow_confirmation_and_trailing_semicolon()
        {
            var confirmations = new FakeConfirmations();
            var writes = new List<string>();
            var source = new ToolSet(new WriteModeSwitch(WriteMode.ReadWrite), confirmations)
                .Write("slow_write", "Slow write",
                    ToolArgs.Schema(new JObject { ["value"] = ToolArgs.Str("Value") }, "value"),
                    args => new ConfirmationRequest { Title = "Slow write", Lines = new[] { "value: " + (string)args["value"] } },
                    async (args, ct) =>
                    {
                        await Task.Delay(300, ct).ConfigureAwait(false);
                        writes.Add((string)args["value"]);
                        return new JObject { ["saved"] = (string)args["value"] };
                    });
            var gateway = new CodeModeToolProvider(source, new CodeModeOptions { ToolAwaitTimeout = TimeSpan.FromSeconds(5) });
            var result = await gateway.CallAsync("execute",
                Args("async () => { const r = await tools.slow_write({ value: 'slow-ok' }); let s = 0; for (let i = 0; i < 500; i++) s += i; return { saved: r.saved, s: s }; };"),
                CancellationToken.None);
            Assert.False(result.IsError, result.Text);
            var json = JObject.Parse(result.Text);
            Assert.Equal("slow-ok", (string)json["saved"]);
            Assert.Equal(124750, (int)json["s"]);
            Assert.Equal(new[] { "slow-ok" }, writes);
        }

        [Fact]
        public async Task Execute_cancels_and_awaits_unawaited_calls_before_returning()
        {
            var confirmations = new FakeConfirmations();
            var writes = new List<string>();
            var source = new ToolSet(new WriteModeSwitch(WriteMode.ReadWrite), confirmations)
                .Write("slow_write", "Slow write",
                    ToolArgs.Schema(new JObject { ["value"] = ToolArgs.Str("Value") }, "value"),
                    args => new ConfirmationRequest { Title = "Slow write", Lines = new[] { "value: " + (string)args["value"] } },
                    async (args, ct) =>
                    {
                        await Task.Delay(400, ct).ConfigureAwait(false);
                        writes.Add((string)args["value"]);
                        return new JObject { ["written"] = true };
                    });
            var gateway = new CodeModeToolProvider(source);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var result = await gateway.CallAsync("execute", Args("async () => { tools.slow_write({ value: 'x' }); return 'done'; }"), CancellationToken.None);
            sw.Stop();
            Assert.False(result.IsError, result.Text);
            Assert.Equal("done", result.Text);
            Assert.Empty(writes);
            Assert.True(sw.ElapsedMilliseconds < 350, "execute waited for the un-awaited write to finish instead of cancelling it: " + sw.ElapsedMilliseconds + " ms");

            var throwing = await gateway.CallAsync("execute", Args("async () => { tools.slow_write({ value: 'y' }); throw new Error('boom'); }"), CancellationToken.None);
            Assert.True(throwing.IsError);
            Assert.Empty(writes);
        }

        [Fact]
        public async Task Execute_serializes_parallel_tool_calls()
        {
            var confirmations = new FakeConfirmations();
            var gate = new object();
            var active = 0;
            var maxActive = 0;
            var source = new ToolSet(new WriteModeSwitch(WriteMode.ReadWrite), confirmations)
                .Read("slow_sum", "Slow sum", ToolArgs.Schema(new JObject
                {
                    ["a"] = new JObject { ["type"] = "number" },
                    ["b"] = new JObject { ["type"] = "number" },
                }, "a", "b"), async (args, ct) =>
                {
                    lock (gate)
                    {
                        active++;
                        if (active > maxActive) maxActive = active;
                    }
                    await Task.Delay(40, ct).ConfigureAwait(false);
                    lock (gate)
                        active--;
                    return new JObject { ["sum"] = (double)args["a"] + (double)args["b"] };
                });
            var gateway = new CodeModeToolProvider(source);
            var result = await gateway.CallAsync("execute",
                Args("async () => { const rs = await Promise.all([tools.slow_sum({ a: 1, b: 2 }), tools.slow_sum({ a: 3, b: 4 }), tools.slow_sum({ a: 5, b: 6 })]); return rs.map(r => r.sum); }"),
                CancellationToken.None);
            Assert.False(result.IsError, result.Text);
            Assert.Equal(new[] { 3, 7, 11 }, JArray.Parse(result.Text).Select(v => (int)v).ToArray());
            Assert.Equal(1, maxActive);
        }

        [Fact]
        public async Task Execute_keeps_tools_call_helper_when_a_tool_is_named_call()
        {
            var confirmations = new FakeConfirmations();
            var source = new ToolSet(new WriteModeSwitch(WriteMode.ReadWrite), confirmations)
                .Read("call", "A tool named call", ToolArgs.Schema(new JObject { ["value"] = ToolArgs.Str("Value") }, "value"),
                    (args, ct) => Task.FromResult<object>(new JObject { ["value"] = (string)args["value"] }));
            var gateway = new CodeModeToolProvider(source);
            var result = await gateway.CallAsync("execute", Args("async () => await tools.call('call', { value: 'via-helper' })"), CancellationToken.None);
            Assert.False(result.IsError, result.Text);
            Assert.Equal("via-helper", (string)JObject.Parse(result.Text)["value"]);
        }

        [Fact]
        public async Task Execute_blocks_huge_string_and_array_allocations_before_allocating()
        {
            var rig = Create(new CodeModeOptions { MaxStringLength = 4096, MaxArraySize = 100000 });
            var repeat = await rig.Gateway.CallAsync("execute", Args("async () => 'x'.repeat(200000000)"), CancellationToken.None);
            Assert.True(repeat.IsError);
            Assert.Contains("string length limit exceeded", repeat.Text);

            var pad = await rig.Gateway.CallAsync("execute", Args("async () => ''.padStart(200000000, 'x')"), CancellationToken.None);
            Assert.True(pad.IsError);
            Assert.Contains("string length limit exceeded", pad.Text);

            var array = await rig.Gateway.CallAsync("execute", Args("async () => new Array(200000000).fill(1)"), CancellationToken.None);
            Assert.True(array.IsError);
        }

        [Fact]
        public async Task Gateway_forwards_tools_changed_from_the_source()
        {
            var rig = Create();
            var changed = 0;
            rig.Gateway.ToolsChanged += (s, e) => changed++;
            rig.Mode.Set(WriteMode.ReadOnly);
            Assert.True(changed > 0);
            rig.Mode.Set(WriteMode.ReadWrite);
            Assert.True(changed >= 2);
            Assert.False(rig.Gateway.ListTools().Single(t => t.Name == "execute").ReadOnly);
        }

        [Fact]
        public void Prompt_notes_explain_code_mode_and_descriptions_are_non_empty()
        {
            var rig = Create();
            var notes = ((IPromptNoteSource)rig.Gateway).PromptNotes();
            Assert.Contains("Code Mode is active", notes);
            Assert.DoesNotContain("list_levels", notes);
            Assert.DoesNotContain("list_levels", rig.Gateway.ListTools().Single(t => t.Name == "execute").Description);
            Assert.Contains("tools.<tool_name>", notes);
            Assert.Contains("search", notes);
            Assert.Contains("execute", notes);
            Assert.All(rig.Gateway.ListTools(), t => Assert.False(string.IsNullOrWhiteSpace(t.Description)));
        }

        [Theory]
        [InlineData("search", null, "Tool search")]
        [InlineData("search", "async () => search('walls', 3)", "Tool search: walls")]
        [InlineData("search", "const a = search('walls'); return [a, describe(['list_levels', 'set_view'])];", "Tool search: walls, list_levels, set_view")]
        [InlineData("search", "async () => search(query)", "Tool search")]
        [InlineData("execute", null, "Script")]
        [InlineData("execute", "async () => 1 + 1", "Script")]
        [InlineData("execute", "async () => { broken(", "Script")]
        [InlineData("execute", "async () => await tools.list_levels({});", "Script: list_levels")]
        [InlineData("execute", "const l = await tools.list_levels({}); for (const x of l) await tools.call('create_level', { name: x }); return tools['list_levels']({});", "Script: list_levels, create_level")]
        [InlineData("execute", "async () => { await tools.search({ query: 'x' }); return tools.call(name); }", "Script")]
        [InlineData("execute", "async () => 'tools.delete_walls()' // tools.delete_walls()", "Script")]
        [InlineData("other", "async () => 1", null)]
        public void A_call_is_labelled_with_what_the_script_works_with(string tool, string code, string expected) =>
            Assert.Equal(expected, ((IToolDescriber)Create().Gateway).Describe(tool, code == null ? new JObject() : Args(code)));

        [Fact]
        public async Task A_refused_call_is_remembered_by_the_id_the_caller_sent()
        {
            var server = new McpServer(new RefusingTools(), "test", "1.0", null, false);
            foreach (var (tool, id) in new[] { ("refuse", "a"), ("fail", "b"), ("refuse", null) })
            {
                var call = new JObject { ["name"] = tool };
                if (id != null)
                    call["_meta"] = new JObject { ["claudecode/toolUseId"] = id };
                var result = await server.HandleRequestAsync("tools/call", call, CancellationToken.None);
                Assert.True((bool)result["isError"]);
            }
            Assert.True(server.TakeDeclined("a"));
            Assert.False(server.TakeDeclined("a"));
            Assert.False(server.TakeDeclined("b"));
        }

        private sealed class RefusingTools : IMcpToolProvider
        {
            public event EventHandler ToolsChanged { add { } remove { } }
            public IReadOnlyList<McpToolDefinition> ListTools() => new McpToolDefinition[0];
            public Task<McpToolResult> CallAsync(string name, JObject arguments, CancellationToken cancellation) =>
                Task.FromResult(name == "refuse" ? McpToolResult.Refused("no") : McpToolResult.Error("broken"));
        }
    }
}
