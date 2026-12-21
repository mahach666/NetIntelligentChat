using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Data;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Modules;
using NetIntelligentChat.Core.Settings;
using NetIntelligentChat.Core.Tools;
using Xunit;

namespace NetIntelligentChat.Core.Tests
{
    /// <summary>Result sets: the store, the transform chain, file formats, tools and the conversation scope.</summary>
    public class DataSetTests
    {
        private static readonly string[] Columns = { "id", "name", "type", "size", "modified" };

        private static DataSetStore SampleStore(out DataSet set)
        {
            var store = new DataSetStore();
            set = store.Add(Columns, new List<object[]>
            {
                new object[] { "a1", "Plan.pdf", "Document", 300L, "2026-01-05T10:00:00" },
                new object[] { "a2", "Estimate.xlsx", "Document", 1200L, "2026-02-01T09:00:00" },
                new object[] { "a3", "Contract.pdf", "Document", 50L, "2026-02-15T12:30:00" },
                new object[] { "a4", "Project A", "Project", null, "2026-03-01T08:00:00" },
                new object[] { "a5", "Project B", "Project", null, "2026-03-02T08:00:00" },
            }, "example", out _);
            return store;
        }

        private static JArray Steps(string json) => JArray.Parse(json);

        private static List<object[]> Run(DataSet set, string steps, DataSetStore store = null, string[] columns = null)
        {
            var table = DataSetOps.Run(set, Steps(steps), store == null ? (Func<string, DataSet>)(id => throw new ToolFailure("no such set")) : store.Get);
            if (columns != null)
                Assert.Equal(columns, table.Columns);
            return table.Rows;
        }

        [Fact]
        public void Integer_ids_stay_distinct_in_filters_and_ordering()
        {
            const long id = 9007199254740993L;
            var set = new DataSetStore().Add(new[] { "id" }, new[] { new object[] { id }, new object[] { id - 1 } }, "ids", out _);
            Assert.Equal(id, Assert.Single(Run(set, "[{where:[{column:'id',op:'eq',value:'9007199254740993'}]}]"))[0]);
            Assert.Equal(id - 1, Assert.Single(Run(set, "[{where:[{column:'id',op:'in',value:[9007199254740992]}]}]"))[0]);
            Assert.Equal(id - 1, Run(set, "[{sort:['id']}]")[0][0]);
            Assert.True(Cells.Compare(long.MinValue, "-9223372036854775807") < 0);
            Assert.True(Cells.Compare("1.5", 2L) < 0);
        }

        [Fact]
        public void Store_numbers_sets_and_forgets_the_oldest_ones()
        {
            var store = new DataSetStore();
            for (var i = 0; i < DataSetStore.MaxSets + 3; i++)
                store.Add(new[] { "x" }, new[] { new object[] { (long)i } }, "n" + i, out _);

            Assert.Equal(DataSetStore.MaxSets, store.List().Count);
            Assert.Throws<ToolFailure>(() => store.Get("s1"));
            Assert.Equal("s" + (DataSetStore.MaxSets + 3), store.List().Last().Id);
            var ex = Assert.Throws<ToolFailure>(() => store.Get("s999"));
            Assert.Contains("Available:", ex.Message);
        }

        [Fact]
        public void Store_truncates_one_huge_set()
        {
            var store = new DataSetStore();
            var rows = Enumerable.Range(0, DataSetStore.MaxRowsPerSet + 5).Select(i => new object[] { (long)i });

            var set = store.Add(new[] { "n" }, rows, "big", out var truncated);

            Assert.True(truncated);
            Assert.Equal(DataSetStore.MaxRowsPerSet, set.Rows.Count);
        }

        [Fact]
        public void Where_filters_by_text_numbers_and_empty_cells()
        {
            var store = SampleStore(out var set);

            Assert.Equal(3, Run(set, "[{\"where\":[{\"column\":\"type\",\"op\":\"eq\",\"value\":\"document\"}]}]").Count);
            Assert.Equal(2, Run(set, "[{\"where\":[{\"column\":\"size\",\"op\":\"gt\",\"value\":100}]}]").Count);
            Assert.Equal(2, Run(set, "[{\"where\":[{\"column\":\"size\",\"op\":\"empty\"}]}]").Count);
            Assert.Equal(2, Run(set, "[{\"where\":[{\"column\":\"name\",\"op\":\"endsWith\",\"value\":\".pdf\"}]}]").Count);
            Assert.Equal(3, Run(set, "[{\"where\":[{\"column\":\"name\",\"op\":\"regex\",\"value\":\"^(Plan|Estimate|Contract)\"}]}]").Count);
            Assert.Equal(4, Run(set, "[{\"whereAny\":[{\"column\":\"id\",\"op\":\"in\",\"value\":[\"a1\",\"a2\"]},{\"column\":\"type\",\"op\":\"eq\",\"value\":\"Project\"}]}]").Count);
            Assert.Equal(5, store.Get("s1").Rows.Count);
        }

        [Fact]
        public void Where_reports_the_valid_columns_when_a_name_is_wrong()
        {
            SampleStore(out var set);

            var ex = Assert.Throws<ToolFailure>(() => Run(set, "[{\"where\":[{\"column\":\"kind\",\"op\":\"eq\",\"value\":\"x\"}]}]"));

            Assert.Contains("Step 1", ex.Message);
            Assert.Contains("id, name, type, size, modified", ex.Message);
        }

        [Fact]
        public void Sort_orders_numbers_as_numbers_and_supports_descending_and_several_keys()
        {
            SampleStore(out var set);

            var bySize = Run(set, "[{\"where\":[{\"column\":\"size\",\"op\":\"notEmpty\"}]},{\"sort\":[\"-size\"]},{\"select\":[\"id\"]}]", columns: new[] { "id" });
            Assert.Equal(new[] { "a2", "a1", "a3" }, bySize.Select(r => (string)r[0]).ToArray());

            var byTypeThenName = Run(set, "[{\"sort\":[\"type\",{\"column\":\"name\",\"desc\":true}]},{\"select\":[\"id\"]}]");
            Assert.Equal(new[] { "a1", "a2", "a3", "a5", "a4" }, byTypeThenName.Select(r => (string)r[0]).ToArray());
        }

        [Fact]
        public void Group_counts_sums_and_lists()
        {
            SampleStore(out var set);

            var rows = Run(set, "[{\"group\":{\"by\":[\"type\"],\"aggs\":[{\"op\":\"count\",\"as\":\"n\"},{\"op\":\"sum\",\"column\":\"size\",\"as\":\"total\"},{\"op\":\"max\",\"column\":\"modified\",\"as\":\"last\"}]}},{\"sort\":[\"type\"]}]",
                columns: new[] { "type", "n", "total", "last" });

            Assert.Equal(new object[] { "Document", 3L, 1550L, "2026-02-15T12:30:00" }, rows[0]);
            Assert.Equal("Project", rows[1][0]);
            Assert.Equal(2L, rows[1][1]);
            Assert.Null(rows[1][2]);
        }

        [Fact]
        public void Group_without_keys_gives_one_total_row_even_for_an_empty_set()
        {
            var store = new DataSetStore();
            var set = store.Add(new[] { "x" }, new List<object[]>(), "empty", out _);

            var rows = Run(set, "[{\"group\":{\"by\":[],\"aggs\":[{\"op\":\"count\",\"as\":\"n\"}]}}]");

            Assert.Equal(0L, Assert.Single(rows)[0]);
        }

        [Fact]
        public void Derive_extracts_the_extension_and_the_month_and_joins_columns()
        {
            SampleStore(out var set);

            var rows = Run(set, "[{\"derive\":{\"as\":\"ext\",\"from\":\"name\",\"op\":\"regex\",\"arg\":\"\\\\.([a-z]+)$\"}},{\"derive\":{\"as\":\"month\",\"from\":\"modified\",\"op\":\"month\"}},{\"derive\":{\"as\":\"label\",\"from\":[\"id\",\"name\"],\"op\":\"concat\",\"arg\":\" / \"}},{\"where\":[{\"column\":\"ext\",\"op\":\"eq\",\"value\":\"pdf\"}]},{\"select\":[\"month\",\"label\"]}]");

            Assert.Equal(2, rows.Count);
            Assert.Equal(new object[] { "2026-01", "a1 / Plan.pdf" }, rows[0]);
        }

        [Fact]
        public void Union_except_intersect_and_join_combine_sets()
        {
            var store = SampleStore(out var set);
            var other = store.Add(new[] { "id", "owner" }, new List<object[]> { new object[] { "a1", "Adams" }, new object[] { "a3", "Brown" }, new object[] { "zz", "Clark" } }, "owners", out _);

            Assert.Equal(2, Run(set, "[{\"intersect\":{\"set\":\"" + other.Id + "\",\"on\":\"id\"}}]", store).Count);
            Assert.Equal(3, Run(set, "[{\"except\":{\"set\":\"" + other.Id + "\",\"on\":\"id\"}}]", store).Count);
            Assert.Equal(8, Run(set, "[{\"union\":\"" + other.Id + "\"}]", store).Count);

            var joined = Run(set, "[{\"join\":{\"set\":\"" + other.Id + "\",\"on\":\"id\",\"select\":[\"owner\"]}},{\"select\":[\"id\",\"owner\"]},{\"limit\":3}]", store);
            Assert.Equal(new object[] { "a1", "Adams" }, joined[0]);
            Assert.Null(joined[1][1]);
            Assert.Equal("Brown", joined[2][1]);
        }

        [Fact]
        public void Distinct_keeps_the_first_row_of_every_value()
        {
            SampleStore(out var set);

            var rows = Run(set, "[{\"distinct\":[\"type\"]}]", columns: new[] { "type" });

            Assert.Equal(new[] { "Document", "Project" }, rows.Select(r => (string)r[0]).ToArray());
        }

        [Fact]
        public void A_step_with_two_actions_is_rejected_with_the_list_of_actions()
        {
            SampleStore(out var set);

            var ex = Assert.Throws<ToolFailure>(() => Run(set, "[{\"limit\":1,\"skip\":1}]"));

            Assert.Contains("single action", ex.Message);
        }

        [Fact]
        public void A_bad_regular_expression_is_a_readable_failure()
        {
            SampleStore(out var set);

            var ex = Assert.Throws<ToolFailure>(() => Run(set, "[{\"where\":[{\"column\":\"name\",\"op\":\"regex\",\"value\":\"(\"}]}]"));

            Assert.Contains("regular", ex.Message);
        }

        // ---- formats ----

        private static readonly string[] FormatColumns = { "id", "name", "n" };

        private static List<object[]> FormatRows() => new List<object[]>
        {
            new object[] { "1", "Plain", 5L },
            new object[] { "2", "With ; separator and \"quotes\"", 2.5 },
            new object[] { "3", "Two\nlines", null },
            new object[] { "4", "=FORMULA()", 7L },
        };

        [Fact]
        public void Csv_round_trips_text_with_separators_quotes_and_line_breaks_and_defuses_formulas()
        {
            var bytes = DataFormats.Write(FormatColumns, FormatRows(), "csv", null);
            Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes.Take(3).ToArray());

            var loaded = DataFormats.Read(bytes, "csv", null, 100);

            Assert.Equal(FormatColumns, loaded.Columns);
            Assert.Equal(4, loaded.Rows.Count);
            Assert.Equal("With ; separator and \"quotes\"", loaded.Rows[1][1]);
            Assert.Equal("Two\nlines", loaded.Rows[2][1]);
            Assert.Equal("'=FORMULA()", loaded.Rows[3][1]);
        }

        [Fact]
        public void Xlsx_round_trips_numbers_and_text()
        {
            var bytes = DataFormats.Write(FormatColumns, FormatRows(), "xlsx", null);

            var loaded = DataFormats.Read(bytes, "xlsx", null, 100);

            Assert.Equal(FormatColumns, loaded.Columns);
            Assert.Equal(4, loaded.Rows.Count);
            Assert.Equal("Plain", loaded.Rows[0][1]);
            Assert.Equal("5", loaded.Rows[0][2]);
            Assert.Equal("2.5", loaded.Rows[1][2]);
            Assert.Equal("Two\nlines", loaded.Rows[2][1]);
        }

        [Fact]
        public void Json_and_jsonl_round_trip_and_keep_numbers_typed()
        {
            foreach (var format in new[] { "json", "jsonl" })
            {
                var loaded = DataFormats.Read(DataFormats.Write(FormatColumns, FormatRows(), format, null), format, null, 100);

                Assert.Equal(FormatColumns, loaded.Columns);
                Assert.Equal(5L, loaded.Rows[0][2]);
                Assert.Equal(2.5, loaded.Rows[1][2]);
                Assert.Null(loaded.Rows[2][2]);
            }
        }

        [Fact]
        public void Csv_reader_detects_the_separator_and_repairs_duplicate_headers()
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes("a,b,a\n1,2,3\n");

            var loaded = DataFormats.Read(bytes, "csv", null, 10);

            Assert.Equal(new[] { "a", "b", "a_2" }, loaded.Columns);
        }

        // ---- tools ----

        private sealed class Rig : IDisposable
        {
            public TempDirectory Dir = new TempDirectory();
            public DataSetStore Store = new DataSetStore();
            public FakeConfirmations Confirmations = new FakeConfirmations();
            public WriteModeSwitch Mode = new WriteModeSwitch(WriteMode.ReadOnly);
            public ToolSet Tools;

            public Rig(bool folderWrite = true, bool withFolder = true)
            {
                var policy = withFolder ? new FolderPolicy(new[] { new FolderGrant { Path = Dir.Path, Write = folderWrite } }) : null;
                Tools = DataSetTools.Create(Store, policy, Mode, Confirmations, null);
            }

            public async Task<JObject> Call(string tool, string json)
            {
                var result = await Tools.CallAsync(tool, JObject.Parse(json), CancellationToken.None);
                Assert.False(result.IsError, result.Text);
                return JObject.Parse(result.Text);
            }

            public void Dispose() => Dir.Dispose();
        }

        [Fact]
        public async Task View_lists_sets_and_pages_through_one()
        {
            using (var rig = new Rig())
            {
                rig.Store.Add(Columns, SampleStore(out var sample).Get("s1").Rows, "example", out _);

                var list = await rig.Call("set_view", "{}");
                Assert.Equal("s1", (string)list["sets"][0]["set"]);

                var page = await rig.Call("set_view", "{\"set\":\"s1\",\"offset\":1,\"limit\":2,\"columns\":[\"id\",\"name\"]}");
                Assert.Equal(5, (int)page["total"]);
                Assert.Equal(2, page["rows"].Count());
                Assert.Equal("a2", (string)page["rows"][0][0]);
                Assert.Equal(3, (int)page["next"]);
            }
        }

        [Fact]
        public async Task Transform_saves_the_result_as_a_new_set_and_leaves_the_source_alone()
        {
            using (var rig = new Rig())
            {
                rig.Store.Add(Columns, SampleStore(out _).Get("s1").Rows, "example", out _);

                var result = await rig.Call("set_transform", "{\"set\":\"s1\",\"steps\":[{\"where\":[{\"column\":\"type\",\"op\":\"eq\",\"value\":\"Project\"}]}]}");

                Assert.Equal("s2", (string)result["set"]);
                Assert.Equal("s1", (string)result["from"]);
                Assert.Equal(2, (int)result["total"]);
                Assert.Equal(5, rig.Store.Get("s1").Rows.Count);
            }
        }

        [Fact]
        public async Task Transform_failure_names_the_step()
        {
            using (var rig = new Rig())
            {
                rig.Store.Add(Columns, SampleStore(out _).Get("s1").Rows, "example", out _);

                var result = await rig.Tools.CallAsync("set_transform", JObject.Parse("{\"set\":\"s1\",\"steps\":[{\"limit\":1},{\"sort\":[\"missing\"]}]}"), CancellationToken.None);

                Assert.True(result.IsError);
                Assert.Contains("Step 2", result.Text);
            }
        }

        [Fact]
        public async Task Export_waits_for_the_card_writes_the_file_and_refuses_overwrite_without_a_flag()
        {
            using (var rig = new Rig())
            {
                rig.Mode.Set(WriteMode.ReadWrite);
                rig.Store.Add(Columns, SampleStore(out _).Get("s1").Rows, "example", out _);
                var path = Path.Combine(rig.Dir.Path, "out", "list.csv");

                var done = await rig.Call("set_export", "{\"set\":\"s1\",\"path\":" + JObject.FromObject(new { p = path })["p"].ToString(Newtonsoft.Json.Formatting.None) + ",\"columns\":[\"id\",\"name\"]}");

                Assert.True((bool)done["written"]);
                Assert.Single(rig.Confirmations.Requests);
                Assert.Contains("New file", string.Join("\n", rig.Confirmations.Requests[0].Lines));
                var loaded = DataFormats.Read(File.ReadAllBytes(path), "csv", null, 100);
                Assert.Equal(new[] { "id", "name" }, loaded.Columns);
                Assert.Equal(5, loaded.Rows.Count);

                var again = await rig.Tools.CallAsync("set_export", JObject.Parse("{\"set\":\"s1\",\"path\":" + JObject.FromObject(new { p = path })["p"].ToString(Newtonsoft.Json.Formatting.None) + "}"), CancellationToken.None);
                Assert.True(again.IsError);
                Assert.Contains("overwrite", again.Text);
            }
        }

        [Fact]
        public async Task Export_is_hidden_in_read_only_mode_and_when_no_folder_may_be_written()
        {
            using (var rig = new Rig())
                Assert.DoesNotContain(rig.Tools.ListTools(), t => t.Name == "set_export");
            using (var rig = new Rig(folderWrite: false))
            {
                rig.Mode.Set(WriteMode.ReadWrite);
                Assert.DoesNotContain(rig.Tools.ListTools(), t => t.Name == "set_export");
                Assert.Contains(rig.Tools.ListTools(), t => t.Name == "set_load");
            }
            using (var rig = new Rig(withFolder: false))
            {
                rig.Mode.Set(WriteMode.ReadWrite);
                Assert.DoesNotContain(rig.Tools.ListTools(), t => t.Name == "set_load" || t.Name == "set_export");
                Assert.Contains(rig.Tools.ListTools(), t => t.Name == "set_transform");
            }
            await Task.CompletedTask;
        }

        [Fact]
        public async Task Export_cancelled_by_the_user_writes_nothing()
        {
            using (var rig = new Rig())
            {
                rig.Mode.Set(WriteMode.ReadWrite);
                rig.Confirmations.Decision = ConfirmationDecision.Rejected;
                rig.Store.Add(Columns, SampleStore(out _).Get("s1").Rows, "example", out _);
                var path = Path.Combine(rig.Dir.Path, "no.csv");

                var result = await rig.Tools.CallAsync("set_export", new JObject { ["set"] = "s1", ["path"] = path }, CancellationToken.None);

                Assert.True(result.IsError);
                Assert.True(result.IsDeclined);
                Assert.False(File.Exists(path));
            }
        }

        [Fact]
        public async Task Load_reads_a_file_from_an_allowed_folder_and_refuses_outside_paths()
        {
            using (var rig = new Rig())
            {
                var path = Path.Combine(rig.Dir.Path, "data.csv");
                File.WriteAllText(path, "code;name\n1;First\n2;Second\n");

                var result = await rig.Call("set_load", new JObject { ["path"] = path }.ToString());

                Assert.Equal("s1", (string)result["set"]);
                Assert.Equal(2, (int)result["total"]);
                Assert.Equal("name", (string)result["columns"][1]);

                var outside = await rig.Tools.CallAsync("set_load", new JObject { ["path"] = Path.Combine(Path.GetTempPath(), "outside.csv") }, CancellationToken.None);
                Assert.True(outside.IsError);
                Assert.Contains("outside the allowed folders", outside.Text);
            }
        }

        [Fact]
        public async Task Publisher_fills_the_set_of_the_current_conversation_and_inlines_rows_without_one()
        {
            var rows = Enumerable.Range(1, 40).Select(i => new object[] { "id" + i, (long)i }).ToList();

            var inline = DataSetPublisher.Publish(new[] { "id", "n" }, rows, "test");
            Assert.Null(inline["set"]);
            Assert.Equal(40, inline["rows"].Count());

            var store = new DataSetStore();
            JObject stored;
            using (DataSetScope.Enter(store))
                stored = DataSetPublisher.Publish(new[] { "id", "n" }, rows, "test", previewRows: 10);

            Assert.Equal("s1", (string)stored["set"]);
            Assert.Equal(40, (int)stored["total"]);
            Assert.Equal(10, stored["rows"].Count());
            Assert.Contains("set_transform", (string)stored["note"]);
            Assert.Null(DataSetScope.Current);
            await Task.CompletedTask;
        }

        [Fact]
        public async Task Composite_provider_gives_host_tools_the_store_of_the_conversation()
        {
            var store = new DataSetStore();
            var host = new ToolSet(new WriteModeSwitch(WriteMode.ReadOnly), new FakeConfirmations())
                .Read("find", "search", ToolArgs.Schema(new JObject()), (args, ct) => Task.FromResult<object>(DataSetPublisher.Publish(new[] { "id" }, new List<object[]> { new object[] { "x" } }, "search")));
            var composite = new CompositeToolProvider(new IMcpToolProvider[] { host }, null, store);

            var result = await composite.CallAsync("find", new JObject(), CancellationToken.None);

            Assert.Equal("s1", (string)JObject.Parse(result.Text)["set"]);
            Assert.Single(store.List());
        }

        [Fact]
        public void The_module_adds_the_tools_and_tells_the_prompt_about_sets()
        {
            using (var dir = new TempDirectory())
            {
                var context = new ToolModuleContext
                {
                    Settings = new ChatSettings(),
                    Paths = ChatPaths.ForLocalAppData(dir.Path, "Host"),
                    Confirmations = new FakeConfirmations(),
                    Mode = new WriteModeSwitch(WriteMode.ReadOnly),
                    Log = (n, d) => { },
                    Providers = new List<IMcpToolProvider>(),
                    Owned = new List<IMcpToolProvider>(),
                    Capabilities = new NetIntelligentChat.Core.Chat.PromptCapabilities(),
                    DataSets = new DataSetStore(),
                };

                new DataSetsModule().ContributeTools(context);

                Assert.Single(context.Providers);
                Assert.True(context.Capabilities.DataSets);
                Assert.Contains("set_transform", NetIntelligentChat.Core.Chat.ChatPrompts.System(new ChatProfile(), null, context.Capabilities));
            }
        }
    }
}
