using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Agent;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.Extensions;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Settings;
using NetIntelligentChat.Core.Tools;
using Xunit;

namespace NetIntelligentChat.Core.Tests
{
    public class FolderPolicyTests
    {
        [Fact]
        public void Paths_outside_granted_folders_and_traversal_are_refused()
        {
            using (var dir = new TempDirectory())
            {
                var work = Path.Combine(dir.Path, "work");
                Directory.CreateDirectory(work);
                var policy = new FolderPolicy(new[] { new FolderGrant { Path = work } });

                Assert.StartsWith(work, policy.Authorize("a.txt", false));
                Assert.Throws<ToolFailure>(() => policy.Authorize(Path.Combine(dir.Path, "other", "a.txt"), false));
                Assert.Throws<ToolFailure>(() => policy.Authorize(Path.Combine("..", "other.txt"), false));
                Assert.Throws<ToolFailure>(() => policy.Authorize(work + "-sibling", false));
            }
        }

        [Fact]
        public void Write_needs_a_writable_grant()
        {
            using (var dir = new TempDirectory())
            {
                var policy = new FolderPolicy(new[] { new FolderGrant { Path = dir.Path, Write = false } });
                var ex = Assert.Throws<ToolFailure>(() => policy.Authorize("x.txt", write: true));
                Assert.Contains("Writing is not allowed", ex.Message);
            }
        }

        [Fact]
        public void Service_folders_are_denied_even_inside_a_granted_parent()
        {
            using (var dir = new TempDirectory())
            {
                var secrets = Path.Combine(dir.Path, "PilotIntelligentChat");
                Directory.CreateDirectory(secrets);
                var policy = new FolderPolicy(new[] { new FolderGrant { Path = dir.Path } }, new[] { secrets });

                Assert.Throws<ToolFailure>(() => policy.Authorize(Path.Combine(secrets, "settings.json"), false));
                Assert.Throws<ToolFailure>(() => policy.Authorize(secrets, false));
            }
        }

        [Fact]
        public void Symlinks_are_not_followed()
        {
            using (var dir = new TempDirectory())
            using (var outside = new TempDirectory())
            {
                File.WriteAllText(Path.Combine(outside.Path, "secret.txt"), "x");
                var link = Path.Combine(dir.Path, "link");
                try
                {
                    Directory.CreateSymbolicLink(link, outside.Path);
                }
                catch (Exception)
                {
                    return; // no permission for symbolic links in this environment: nothing to check
                }
                var policy = new FolderPolicy(new[] { new FolderGrant { Path = dir.Path } });

                var ex = Assert.Throws<ToolFailure>(() => policy.Authorize(Path.Combine("link", "secret.txt"), false));
                Assert.Contains("link", ex.Message);
            }
        }

        [Fact]
        public void Nothing_is_allowed_without_folders()
        {
            var policy = new FolderPolicy(new FolderGrant[0]);
            Assert.False(policy.HasFolders);
            Assert.Throws<ToolFailure>(() => policy.Authorize("a.txt", false));
        }
    }

    public class FileToolsTests
    {
        private sealed class Rig : IDisposable
        {
            public TempDirectory Dir = new TempDirectory();
            public FakeConfirmations Confirmations = new FakeConfirmations();
            public WriteModeSwitch Mode = new WriteModeSwitch();
            public FileTools Tools;

            public Rig(bool write = true, int maxKb = 256)
            {
                Tools = new FileTools(new FolderPolicy(new[] { new FolderGrant { Path = Dir.Path, Write = write } }), Mode, Confirmations, maxKb);
            }

            public async Task<(bool IsError, JObject Json, string Text)> Call(string name, object args)
            {
                var result = await Tools.CallAsync(name, JObject.FromObject(args), CancellationToken.None);
                JObject json = null;
                if (!result.IsError)
                    json = JObject.Parse(result.Text);
                return (result.IsError, json, result.Text);
            }

            public string File(string name, string content = null)
            {
                var path = Path.Combine(Dir.Path, name);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                if (content != null)
                    System.IO.File.WriteAllText(path, content, new UTF8Encoding(false));
                return path;
            }

            public void Dispose() => Dir.Dispose();
        }

        [Fact]
        public void Without_folders_no_tools_are_offered_and_write_tools_hide_in_read_only_mode()
        {
            var empty = new FileTools(new FolderPolicy(new FolderGrant[0]), new WriteModeSwitch(), new FakeConfirmations());
            Assert.Empty(empty.ListTools());

            using (var rig = new Rig())
            {
                Assert.Equal(new[] { "fs_list", "fs_read", "fs_search" }, rig.Tools.ListTools().Select(t => t.Name).ToArray());
                rig.Mode.Set(WriteMode.ReadWrite);
                Assert.Equal(5, rig.Tools.ListTools().Count);
            }
        }

        [Fact]
        public async Task List_shows_directories_first_and_counts()
        {
            using (var rig = new Rig())
            {
                rig.File("b.txt", "b");
                rig.File("a.txt", "a");
                rig.File("docs/readme.md", "r");

                var (isError, json, _) = await rig.Call("fs_list", new { path = "." });

                Assert.False(isError);
                var names = json["entries"].Select(e => (string)e["name"]).ToArray();
                Assert.Equal(new[] { "docs", "a.txt", "b.txt" }, names);
                Assert.Equal("dir", (string)json["entries"][0]["type"]);
                Assert.Equal(3, (int)json["total"]);
            }
        }

        [Fact]
        public async Task Read_numbers_lines_and_supports_offset_and_limit()
        {
            using (var rig = new Rig())
            {
                rig.File("a.txt", "one\ntwo\nthree\nfour\n");

                var (_, json, _) = await rig.Call("fs_read", new { path = "a.txt", offset = 2, limit = 2 });

                Assert.Equal("2\ttwo\n3\tthree", (string)json["text"]);
                Assert.Equal(2, (int)json["fromLine"]);
                Assert.True((bool)json["truncated"]);
            }
        }

        [Fact]
        public async Task Read_refuses_binary_files_and_reports_big_files_as_truncated()
        {
            using (var rig = new Rig(maxKb: 4))
            {
                File.WriteAllBytes(rig.File("a.bin"), new byte[] { 1, 2, 0, 3 });
                rig.File("big.txt", new string('x', 10000));

                var binary = await rig.Call("fs_read", new { path = "a.bin" });
                var big = await rig.Call("fs_read", new { path = "big.txt" });

                Assert.True(binary.IsError);
                Assert.Contains("binary", binary.Text);
                Assert.True((bool)big.Json["truncated"]);
                Assert.Contains("limit", (string)big.Json["note"]);
            }
        }

        [Fact]
        public async Task Read_decodes_windows_1251_when_it_is_not_utf8()
        {
            using (var rig = new Rig())
            {
                System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
                File.WriteAllBytes(rig.File("old.txt"), Encoding.GetEncoding(1251).GetBytes("Hello, world"));

                var (_, json, _) = await rig.Call("fs_read", new { path = "old.txt" });

                Assert.Contains("Hello, world", (string)json["text"]);
            }
        }

        [Fact]
        public async Task Search_finds_text_in_files_and_skips_service_folders()
        {
            using (var rig = new Rig())
            {
                rig.File("src/a.cs", "class A {}\n// TODO: check\n");
                rig.File("src/b.txt", "todo in another file");
                rig.File(".git/config", "todo hidden");
                rig.File("bin/x.txt", "todo bin");

                var (_, json, _) = await rig.Call("fs_search", new { pattern = "todo", path = "." });

                var files = json["matches"].Select(m => Path.GetFileName((string)m["file"])).OrderBy(x => x).ToArray();
                Assert.Equal(new[] { "a.cs", "b.txt" }, files);
                Assert.Equal(2, (int)json["matches"].First(m => ((string)m["file"]).EndsWith("a.cs"))["line"]);

                var onlyCs = await rig.Call("fs_search", new { pattern = "todo", glob = "*.cs" });
                Assert.Single(onlyCs.Json["matches"]);
            }
        }

        [Fact]
        public async Task Search_rejects_broken_regex()
        {
            using (var rig = new Rig())
            {
                var result = await rig.Call("fs_search", new { pattern = "(", regex = true });
                Assert.True(result.IsError);
                Assert.Contains("regular", result.Text);
            }
        }

        [Fact]
        public async Task Write_is_refused_in_read_only_mode_and_nothing_is_asked()
        {
            using (var rig = new Rig())
            {
                var result = await rig.Call("fs_write", new { path = "n.txt", content = "x" });

                Assert.True(result.IsError);
                Assert.Contains("Read only", result.Text);
                Assert.Empty(rig.Confirmations.Requests);
                Assert.False(File.Exists(Path.Combine(rig.Dir.Path, "n.txt")));
            }
        }

        [Fact]
        public async Task Write_creates_a_file_only_after_approval()
        {
            using (var rig = new Rig())
            {
                rig.Mode.Set(WriteMode.ReadWrite);
                rig.Confirmations.Decision = ConfirmationDecision.Rejected;
                var rejected = await rig.Call("fs_write", new { path = "docs/n.txt", content = "hello" });
                Assert.True(rejected.IsError);
                Assert.False(File.Exists(Path.Combine(rig.Dir.Path, "docs", "n.txt")));

                rig.Confirmations.Decision = ConfirmationDecision.Approved;
                var approved = await rig.Call("fs_write", new { path = "docs/n.txt", content = "hello" });

                Assert.False(approved.IsError);
                Assert.Equal("hello", File.ReadAllText(Path.Combine(rig.Dir.Path, "docs", "n.txt")));
                Assert.Contains(rig.Confirmations.Requests.Last().Lines, l => l.Contains("New file"));
            }
        }

        [Fact]
        public async Task Write_does_not_overwrite_without_the_flag()
        {
            using (var rig = new Rig())
            {
                rig.Mode.Set(WriteMode.ReadWrite);
                var path = rig.File("a.txt", "old");

                var refused = await rig.Call("fs_write", new { path = "a.txt", content = "new" });
                Assert.True(refused.IsError);
                Assert.Equal("old", File.ReadAllText(path));

                var allowed = await rig.Call("fs_write", new { path = "a.txt", content = "new", overwrite = true });
                Assert.False(allowed.IsError);
                Assert.Equal("new", File.ReadAllText(path));
            }
        }

        [Fact]
        public async Task Write_to_a_read_only_folder_is_refused()
        {
            using (var rig = new Rig(write: false))
            {
                rig.Mode.Set(WriteMode.ReadWrite);
                Assert.DoesNotContain(rig.Tools.ListTools(), t => t.Name == "fs_write");

                var result = await rig.Call("fs_write", new { path = "a.txt", content = "x" });

                Assert.True(result.IsError);
                Assert.Empty(rig.Confirmations.Requests);
            }
        }

        [Fact]
        public async Task Edit_replaces_a_unique_fragment_keeps_line_endings_and_shows_a_preview()
        {
            using (var rig = new Rig())
            {
                rig.Mode.Set(WriteMode.ReadWrite);
                var path = rig.File("a.txt");
                File.WriteAllText(path, "line 1\r\nline 2\r\nline 3\r\n");

                var result = await rig.Call("fs_edit", new { path = "a.txt", old = "line 2", @new = "second" });

                Assert.False(result.IsError);
                Assert.Equal("line 1\r\nsecond\r\nline 3\r\n", File.ReadAllText(path));
                var lines = rig.Confirmations.Requests.Single().Lines;
                Assert.Contains("Before:", lines);
                Assert.Contains("After:", lines);
            }
        }

        [Fact]
        public async Task Edit_requires_exactly_one_match_unless_replace_all()
        {
            using (var rig = new Rig())
            {
                rig.Mode.Set(WriteMode.ReadWrite);
                var path = rig.File("a.txt", "x x x");

                var many = await rig.Call("fs_edit", new { path = "a.txt", old = "x", @new = "y" });
                var none = await rig.Call("fs_edit", new { path = "a.txt", old = "z", @new = "y" });
                Assert.True(many.IsError);
                Assert.Contains("3 times", many.Text);
                Assert.True(none.IsError);
                Assert.Equal("x x x", File.ReadAllText(path));

                var all = await rig.Call("fs_edit", new { path = "a.txt", old = "x", @new = "y", replaceAll = true });
                Assert.False(all.IsError);
                Assert.Equal("y y y", File.ReadAllText(path));
            }
        }

        [Fact]
        public async Task Describe_names_calls_for_the_chat()
        {
            using (var rig = new Rig())
            {
                Assert.Equal("Files: read a.txt", rig.Tools.Describe("fs_read", new JObject { ["path"] = "a.txt" }));
                Assert.Null(rig.Tools.Describe("whoami", new JObject()));
                await Task.CompletedTask;
            }
        }
    }

    public class WebToolsTests
    {
        private static HttpResponseMessage Html(string html, string type = "text/html; charset=utf-8") =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(html, new UTF8Encoding(false), type.Split(';')[0]) };

        private static async Task<McpToolResult> Fetch(WebTools tools, string url) =>
            await tools.CallAsync("web_fetch", new JObject { ["url"] = url }, CancellationToken.None);

        [Fact]
        public async Task Allowed_host_is_fetched_without_a_question_and_html_becomes_text()
        {
            var handler = new FakeHandler((i, r, b) => Html("<html><head><title>Policy</title><style>p{}</style></head><body><h1>Heading</h1><p>First &amp; second</p><script>x()</script></body></html>"));
            var confirmations = new FakeConfirmations();
            var tools = new WebTools(new HttpClient(handler), confirmations, "wiki.corp.local");

            var result = await Fetch(tools, "http://wiki.corp.local/page");

            Assert.False(result.IsError);
            var json = JObject.Parse(result.Text);
            Assert.Equal("Policy", (string)json["title"]);
            Assert.Contains("First & second", (string)json["text"]);
            Assert.DoesNotContain("x()", (string)json["text"]);
            Assert.Empty(confirmations.Requests);
        }

        [Fact]
        public async Task New_host_needs_a_card_and_approval_lasts_for_the_chat()
        {
            var handler = new FakeHandler((i, r, b) => Html("ok", "text/plain"));
            var confirmations = new FakeConfirmations();
            var tools = new WebTools(new HttpClient(handler), confirmations, null);

            Assert.False((await Fetch(tools, "https://example.test/a")).IsError);
            Assert.False((await Fetch(tools, "https://example.test/b")).IsError);

            Assert.Single(confirmations.Requests);
            Assert.Contains(confirmations.Requests[0].Lines, l => l.Contains("example.test"));
        }

        [Fact]
        public async Task Rejected_host_is_not_contacted()
        {
            var handler = new FakeHandler((i, r, b) => Html("ok", "text/plain"));
            var tools = new WebTools(new HttpClient(handler), new FakeConfirmations { Decision = ConfirmationDecision.Rejected }, null);

            var result = await Fetch(tools, "https://evil.test/?data=secret");

            Assert.True(result.IsError);
            Assert.Empty(handler.Requests);
        }

        [Fact]
        public async Task Wildcard_hosts_cover_subdomains_but_not_lookalikes()
        {
            var handler = new FakeHandler((i, r, b) => Html("ok", "text/plain"));
            var confirmations = new FakeConfirmations();
            var tools = new WebTools(new HttpClient(handler), confirmations, "*.corp.local");

            await Fetch(tools, "http://rag.corp.local/q");
            Assert.Empty(confirmations.Requests);

            await Fetch(tools, "http://evilcorp.local/q");
            Assert.Single(confirmations.Requests);
        }

        [Fact]
        public async Task Redirect_to_another_host_asks_again()
        {
            var handler = new FakeHandler((i, r, b) =>
            {
                if (r.RequestUri.Host == "a.test")
                {
                    var redirect = new HttpResponseMessage(HttpStatusCode.Found);
                    redirect.Headers.Location = new Uri("https://b.test/final");
                    return redirect;
                }
                return Html("end", "text/plain");
            });
            var confirmations = new FakeConfirmations();
            var tools = new WebTools(new HttpClient(handler), confirmations, "a.test");

            var result = await Fetch(tools, "https://a.test/start");

            Assert.False(result.IsError);
            Assert.Single(confirmations.Requests);
            Assert.Contains(confirmations.Requests[0].Lines, l => l.Contains("b.test"));
        }

        [Theory]
        [InlineData("file:///etc/passwd")]
        [InlineData("ftp://x.test/a")]
        [InlineData("not an address")]
        [InlineData("http://user:pass@x.test/")]
        public async Task Unsafe_or_bad_addresses_are_refused(string url)
        {
            var handler = new FakeHandler((i, r, b) => Html("ok", "text/plain"));
            var tools = new WebTools(new HttpClient(handler), new FakeConfirmations(), "*");

            Assert.True((await Fetch(tools, url)).IsError);
            Assert.Empty(handler.Requests);
        }

        [Fact]
        public async Task Binary_content_and_errors_are_reported()
        {
            var tools = new WebTools(new HttpClient(new FakeHandler((i, r, b) => i == 0
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[] { 1, 2 }) { Headers = { { "Content-Type", "application/pdf" } } } }
                : new HttpResponseMessage(HttpStatusCode.NotFound))), new FakeConfirmations(), "x.test");

            var pdf = await Fetch(tools, "http://x.test/a.pdf");
            var missing = await Fetch(tools, "http://x.test/none");

            Assert.True(pdf.IsError);
            Assert.Contains("application/pdf", pdf.Text);
            Assert.True(missing.IsError);
            Assert.Contains("404", missing.Text);
        }

        [Fact]
        public async Task Long_text_is_cut_to_the_requested_size()
        {
            var tools = new WebTools(new HttpClient(new FakeHandler((i, r, b) => Html(new string('x', 5000), "text/plain"))), new FakeConfirmations(), "x.test");

            var result = await tools.CallAsync("web_fetch", new JObject { ["url"] = "http://x.test/", ["maxChars"] = 1000 }, CancellationToken.None);

            var json = JObject.Parse(result.Text);
            Assert.Equal(1000, ((string)json["text"]).Length);
            Assert.True((bool)json["truncated"]);
        }
    }

    public class HtmlTextTests
    {
        [Fact]
        public void Tables_lists_and_entities_become_readable_text()
        {
            var text = HtmlText.Convert("<ul><li>One</li><li>Two&nbsp;three</li></ul><table><tr><td>a</td><td>b</td></tr></table><!-- hidden -->");
            Assert.Contains("One\nTwo three", text);
            Assert.Contains("a\tb", text);
            Assert.DoesNotContain("hidden", text);
        }
    }

    public class McpClientTests
    {
        private sealed class ScriptedTransport : IMcpTransport
        {
            public List<string> Calls { get; } = new List<string>();
            public Func<string, JToken, JToken> Handler { get; set; }
            public string ProtocolVersion { get; set; }
            public bool Disposed { get; private set; }

            public Task<JToken> RequestAsync(string method, JToken parameters, CancellationToken cancellation)
            {
                Calls.Add(method);
                return Task.FromResult(Handler(method, parameters));
            }

            public Task NotifyAsync(string method, JToken parameters, CancellationToken cancellation)
            {
                Calls.Add("notify:" + method);
                return Task.CompletedTask;
            }

            public string Diagnostics() => "stderr-text";
            public void Dispose() => Disposed = true;
        }

        private static JToken Server(string method, JToken p)
        {
            switch (method)
            {
                case "initialize":
                    return JObject.Parse("{\"protocolVersion\":\"2025-03-26\",\"serverInfo\":{\"name\":\"rag\"},\"capabilities\":{}}");
                case "tools/list":
                    return JObject.Parse("{\"tools\":[{\"name\":\"search\",\"description\":\"Search\",\"inputSchema\":{\"type\":\"object\",\"properties\":{\"q\":{\"type\":\"string\"}}},\"annotations\":{\"readOnlyHint\":true}},{\"name\":\"delete doc\",\"description\":\"Deletes\"}]}");
                case "tools/call":
                    return JObject.Parse("{\"content\":[{\"type\":\"text\",\"text\":\"found: " + (string)p["arguments"]["q"] + "\"},{\"type\":\"image\",\"data\":\"AAAA\"}]}");
                default:
                    return new JObject();
            }
        }

        [Fact]
        public async Task Client_initializes_lists_and_calls_tools()
        {
            var transport = new ScriptedTransport { Handler = Server };
            var client = new McpClient(transport, "rag");

            await client.InitializeAsync(CancellationToken.None);
            var tools = await client.ListToolsAsync(CancellationToken.None);
            var result = await client.CallToolAsync("search", new JObject { ["q"] = "contract" }, CancellationToken.None);

            Assert.Equal("2025-03-26", transport.ProtocolVersion);
            Assert.Contains("notify:notifications/initialized", transport.Calls);
            Assert.Equal(2, tools.Count);
            Assert.True(tools[0].ReadOnlyHint);
            Assert.False(tools[1].ReadOnlyHint);
            Assert.False(result.IsError);
            Assert.Contains("found: contract", result.Text);
            Assert.Single(result.Images);
        }

        [Fact]
        public async Task Error_result_is_passed_to_the_model_as_an_error()
        {
            var transport = new ScriptedTransport { Handler = (m, p) => JObject.Parse("{\"isError\":true,\"content\":[{\"type\":\"text\",\"text\":\"no access\"}]}") };

            var result = await new McpClient(transport, "x").CallToolAsync("t", null, CancellationToken.None);

            Assert.True(result.IsError);
            Assert.Equal("no access", result.Text);
        }

        [Fact]
        public async Task Http_transport_reads_json_and_sse_replies_and_keeps_the_session()
        {
            var seen = new List<HttpRequestMessage>();
            var handler = new FakeHandler((i, r, b) =>
            {
                seen.Add(r);
                var request = JObject.Parse(b);
                var method = (string)request["method"];
                if (method == "notifications/initialized")
                    return new HttpResponseMessage(HttpStatusCode.Accepted);
                if (method == "initialize")
                {
                    var init = FakeHandler.Json(HttpStatusCode.OK, "{\"jsonrpc\":\"2.0\",\"id\":" + request["id"] + ",\"result\":{\"protocolVersion\":\"2025-06-18\"}}");
                    init.Headers.Add("Mcp-Session-Id", "sess-1");
                    return init;
                }
                var sse = "event: message\ndata: {\"jsonrpc\":\"2.0\",\"method\":\"notifications/progress\",\"params\":{}}\n\nevent: message\ndata: {\"jsonrpc\":\"2.0\",\"id\":" + request["id"] + ",\"result\":{\"tools\":[]}}\n\n";
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(sse, new UTF8Encoding(false), "text/event-stream") };
            });
            var transport = new HttpMcpTransport(new HttpClient(handler), new Uri("https://rag.corp.local/mcp"),
                new[] { new EnvVarSetting { Name = "Authorization", Value = "Bearer t", Secret = true } });
            var client = new McpClient(transport, "rag");

            await client.InitializeAsync(CancellationToken.None);
            var tools = await client.ListToolsAsync(CancellationToken.None);

            Assert.Empty(tools);
            Assert.Equal("Bearer t", seen[0].Headers.GetValues("Authorization").Single());
            var listRequest = seen.Last();
            Assert.Equal("sess-1", listRequest.Headers.GetValues("Mcp-Session-Id").Single());
            Assert.Equal("2025-06-18", listRequest.Headers.GetValues("MCP-Protocol-Version").Single());
        }

        [Fact]
        public async Task Http_error_status_becomes_a_readable_error()
        {
            var transport = new HttpMcpTransport(new HttpClient(new FakeHandler((i, r, b) => new HttpResponseMessage(HttpStatusCode.Unauthorized))), new Uri("https://x.test/mcp"), null);
            var ex = await Assert.ThrowsAsync<Rpc.JsonRpcException>(() => new McpClient(transport, "x").InitializeAsync(CancellationToken.None));
            Assert.Contains("401", ex.Message);
        }
    }

    public class McpExtensionsTests
    {
        private sealed class FakeTransport : IMcpTransport
        {
            public bool FailInit;
            public string ProtocolVersion { get; set; }
            public List<JObject> Calls = new List<JObject>();
            public bool Disposed;

            public Task<JToken> RequestAsync(string method, JToken parameters, CancellationToken cancellation)
            {
                if (method == "initialize")
                {
                    if (FailInit)
                        throw new Rpc.JsonRpcException(-1, "server unavailable");
                    return Task.FromResult<JToken>(new JObject { ["protocolVersion"] = "2025-06-18" });
                }
                if (method == "tools/list")
                    return Task.FromResult<JToken>(JObject.Parse("{\"tools\":[{\"name\":\"search\",\"description\":\"Search\",\"annotations\":{\"readOnlyHint\":true}},{\"name\":\"index.docs\",\"description\":\"Indexes\"}]}"));
                Calls.Add((JObject)parameters);
                return Task.FromResult<JToken>(JObject.Parse("{\"content\":[{\"type\":\"text\",\"text\":\"ok\"}]}"));
            }

            public Task NotifyAsync(string method, JToken parameters, CancellationToken cancellation) => Task.CompletedTask;
            public string Diagnostics() => "";
            public void Dispose() => Disposed = true;
        }

        private static McpExtensions Create(IEnumerable<McpServerSetting> servers, Func<McpServerSetting, IMcpTransport> transports, FakeConfirmations confirmations, List<string> notices = null, bool allowLocal = false) =>
            new McpExtensions(servers, allowLocal, transports, confirmations, n => notices?.Add(n));

        [Fact]
        public async Task DeskDive_is_opt_in_and_declined_calls_never_reach_the_desktop()
        {
            var server = McpServerSetting.DeskDive(@"C:\Tools\deskdive.exe");
            Assert.False(server.Enabled);
            Assert.Equal("mcp", server.Arguments);
            Assert.Equal(McpConfirm.Ask, server.Confirm);
            server.Enabled = true;
            server.Confirm = McpConfirm.Never;
            var transport = new FakeTransport();
            var confirmations = new FakeConfirmations { Decision = ConfirmationDecision.Rejected };
            using var blocked = Create(new[] { server }, _ => transport, confirmations);
            await blocked.InitializeAsync(CancellationToken.None);
            Assert.Empty(blocked.ListTools());
            using var allowed = Create(new[] { server }, _ => transport, confirmations, allowLocal: true);
            await allowed.InitializeAsync(CancellationToken.None);
            var result = await allowed.CallAsync("deskdive_search", new JObject(), CancellationToken.None);
            Assert.True(result.IsDeclined);
            Assert.Single(confirmations.Requests);
            Assert.Empty(transport.Calls);
        }

        [Fact]
        public async Task Tools_get_the_server_prefix_and_valid_names()
        {
            var extensions = Create(new[] { new McpServerSetting { Name = "RAG server", Url = "https://rag.test/mcp" } }, s => new FakeTransport(), new FakeConfirmations());

            await extensions.InitializeAsync(CancellationToken.None);

            Assert.Equal(new[] { "RAG_server_search", "RAG_server_index_docs" }, extensions.ListTools().Select(t => t.Name).ToArray());
            Assert.All(extensions.ListTools(), t => Assert.Matches("^[A-Za-z0-9_-]{1,64}$", t.Name));
        }

        [Fact]
        public async Task Two_servers_with_the_same_name_do_not_collide()
        {
            var extensions = Create(new[]
            {
                new McpServerSetting { Name = "rag", Url = "https://a.test/mcp" },
                new McpServerSetting { Name = "rag", Url = "https://b.test/mcp" },
            }, s => new FakeTransport(), new FakeConfirmations());

            await extensions.InitializeAsync(CancellationToken.None);

            var names = extensions.ListTools().Select(t => t.Name).ToList();
            Assert.Equal(names.Count, names.Distinct().Count());
            Assert.Equal(4, names.Count);
        }

        [Fact]
        public async Task Failed_server_is_reported_and_others_keep_working()
        {
            var notices = new List<string>();
            var extensions = Create(new[]
            {
                new McpServerSetting { Name = "bad", Url = "https://bad.test/mcp" },
                new McpServerSetting { Name = "good", Url = "https://good.test/mcp" },
            }, s => new FakeTransport { FailInit = s.Name == "bad" }, new FakeConfirmations(), notices);

            await extensions.InitializeAsync(CancellationToken.None);

            Assert.Contains(notices, n => n.Contains("“bad”") && n.Contains("server unavailable"));
            Assert.All(extensions.ListTools(), t => Assert.StartsWith("good_", t.Name));
        }

        [Fact]
        public async Task Local_servers_are_skipped_unless_allowed()
        {
            var notices = new List<string>();
            var created = 0;
            var server = new McpServerSetting { Name = "files", Command = "npx", Arguments = "-y some-mcp" };

            var denied = Create(new[] { server }, s => { created++; return new FakeTransport(); }, new FakeConfirmations(), notices);
            await denied.InitializeAsync(CancellationToken.None);
            Assert.Equal(0, created);
            Assert.Contains(notices, n => n.Contains("local program"));

            var allowed = Create(new[] { server }, s => { created++; return new FakeTransport(); }, new FakeConfirmations(), allowLocal: true);
            await allowed.InitializeAsync(CancellationToken.None);
            Assert.Equal(1, created);
            Assert.NotEmpty(allowed.ListTools());
        }

        [Fact]
        public async Task Ask_mode_requires_a_card_for_every_call_and_rejection_blocks_the_call()
        {
            var transport = new FakeTransport();
            var confirmations = new FakeConfirmations { Decision = ConfirmationDecision.Rejected };
            var extensions = Create(new[] { new McpServerSetting { Name = "rag", Url = "https://rag.test/mcp", Confirm = McpConfirm.Ask } }, s => transport, confirmations);
            await extensions.InitializeAsync(CancellationToken.None);

            var rejected = await extensions.CallAsync("rag_search", new JObject { ["q"] = "x" }, CancellationToken.None);
            Assert.True(rejected.IsError);
            Assert.Empty(transport.Calls);

            confirmations.Decision = ConfirmationDecision.Approved;
            var approved = await extensions.CallAsync("rag_search", new JObject { ["q"] = "x" }, CancellationToken.None);
            Assert.False(approved.IsError);
            Assert.Equal("search", (string)transport.Calls.Single()["name"]);
            Assert.Equal(2, confirmations.Requests.Count);
        }

        [Fact]
        public async Task Read_only_auto_mode_skips_the_card_only_for_read_only_tools()
        {
            var confirmations = new FakeConfirmations();
            var extensions = Create(new[] { new McpServerSetting { Name = "rag", Url = "https://rag.test/mcp", Confirm = McpConfirm.ReadOnlyAuto } }, s => new FakeTransport(), confirmations);
            await extensions.InitializeAsync(CancellationToken.None);

            await extensions.CallAsync("rag_search", new JObject(), CancellationToken.None);
            Assert.Empty(confirmations.Requests);

            await extensions.CallAsync("rag_index_docs", new JObject(), CancellationToken.None);
            Assert.Single(confirmations.Requests);
        }

        [Fact]
        public async Task Never_mode_trusts_the_server_and_dispose_closes_connections()
        {
            var transport = new FakeTransport();
            var confirmations = new FakeConfirmations();
            var extensions = Create(new[] { new McpServerSetting { Name = "rag", Url = "https://rag.test/mcp", Confirm = McpConfirm.Never } }, s => transport, confirmations);
            await extensions.InitializeAsync(CancellationToken.None);

            await extensions.CallAsync("rag_index_docs", new JObject(), CancellationToken.None);
            extensions.Dispose();

            Assert.Empty(confirmations.Requests);
            Assert.True(transport.Disposed);
            Assert.Empty(extensions.ListTools());
        }

        [Fact]
        public async Task Disabled_servers_are_ignored_and_describe_names_the_call()
        {
            var extensions = Create(new[]
            {
                new McpServerSetting { Name = "off", Url = "https://off.test/mcp", Enabled = false },
                new McpServerSetting { Name = "rag", Url = "https://rag.test/mcp" },
            }, s => new FakeTransport(), new FakeConfirmations());
            await extensions.InitializeAsync(CancellationToken.None);

            Assert.All(extensions.ListTools(), t => Assert.StartsWith("rag_", t.Name));
            Assert.Equal("Extension rag: search", extensions.Describe("rag_search", new JObject()));
        }

        [Fact]
        public void Commands_are_found_in_path_with_windows_extensions()
        {
            using (var dir = new TempDirectory())
            {
                File.WriteAllText(Path.Combine(dir.Path, "npx.cmd"), "");

                Assert.Equal(Path.Combine(dir.Path, "npx.cmd"), McpExtensions.ResolveCommand("npx", dir.Path));
                Assert.Null(McpExtensions.ResolveCommand("nothing", dir.Path));
            }
        }
    }

    public class CompositeToolProviderTests
    {
        private sealed class Stub : IMcpToolProvider, IToolSession, IToolDescriber
        {
            private readonly string _name;
            public bool Initialized;
            public bool Disposed;

            public Stub(string name) { _name = name; }

            public event EventHandler ToolsChanged { add { } remove { } }
            public IReadOnlyList<McpToolDefinition> ListTools() => new[] { new McpToolDefinition(_name, "d", null, true) };
            public Task<McpToolResult> CallAsync(string name, JObject arguments, CancellationToken cancellation) => Task.FromResult(McpToolResult.Ok(_name));
            public Task InitializeAsync(CancellationToken cancellation) { Initialized = true; return Task.CompletedTask; }
            public void Dispose() { Disposed = true; }
            public string Describe(string toolName, JObject arguments) => "description " + _name;
        }

        [Fact]
        public async Task Routes_by_name_first_provider_wins_and_owned_ones_are_managed()
        {
            var shared = new Stub("same");
            var owned = new Stub("other");
            var duplicate = new Stub("same");
            var composite = new CompositeToolProvider(new IMcpToolProvider[] { shared, owned, duplicate }, new IMcpToolProvider[] { owned, duplicate });

            await composite.InitializeAsync(CancellationToken.None);
            composite.Dispose();

            Assert.Equal(new[] { "same", "other" }, composite.ListTools().Select(t => t.Name).ToArray());
            Assert.Equal("same", (await composite.CallAsync("same", new JObject(), CancellationToken.None)).Text);
            Assert.Equal("description other", composite.Describe("other", new JObject()));
            Assert.True(owned.Initialized);
            Assert.True(owned.Disposed);
            Assert.False(shared.Initialized);
            Assert.False(shared.Disposed);
            Assert.True((await composite.CallAsync("missing", new JObject(), CancellationToken.None)).IsError);
        }
    }

    public class UserContentTests
    {
        [Fact]
        public void Instruction_files_are_joined_and_limited()
        {
            using (var dir = new TempDirectory())
            {
                File.WriteAllText(Path.Combine(dir.Path, "01-terms.md"), "CPE - chief project engineer");
                File.WriteAllText(Path.Combine(dir.Path, "02-rules.txt"), "Answer briefly");
                File.WriteAllText(Path.Combine(dir.Path, "image.png"), "not text");
                File.WriteAllText(Path.Combine(dir.Path, "big.md"), new string('x', 20000));

                var text = InstructionFiles.Load(dir.Path);

                Assert.Contains("CPE", text);
                Assert.Contains("Answer briefly", text);
                Assert.DoesNotContain("not text", text);
                Assert.True(text.Length <= InstructionFiles.MaxTotalChars + 200);
                Assert.Equal("", InstructionFiles.Load(Path.Combine(dir.Path, "none")));
            }
        }

        private static IReadOnlyList<SlashCommand> Commands(TempDirectory dir)
        {
            File.WriteAllText(Path.Combine(dir.Path, "summary.md"), "# Retell briefly\nSummarize the object: $ARGUMENTS");
            File.WriteAllText(Path.Combine(dir.Path, "check.md"), "Check the completeness of the selected object.");
            return SlashCommands.Load(dir.Path);
        }

        [Fact]
        public void Commands_expand_arguments_and_append_them_when_there_is_no_placeholder()
        {
            using (var dir = new TempDirectory())
            {
                var commands = Commands(dir);

                var withPlaceholder = SlashCommands.Resolve("/summary project Alpha", commands);
                var without = SlashCommands.Resolve("/check urgent", commands);

                Assert.Equal(SlashKind.Expanded, withPlaceholder.Kind);
                Assert.Equal("Summarize the object: project Alpha", withPlaceholder.Text);
                Assert.Equal("Check the completeness of the selected object.\n\nurgent", without.Text);
                Assert.Equal("Retell briefly", commands.Single(c => c.Name == "summary").Description);
            }
        }

        [Fact]
        public void Help_unknown_commands_and_plain_text_are_distinguished()
        {
            using (var dir = new TempDirectory())
            {
                var commands = Commands(dir);

                var help = SlashCommands.Resolve("/help", commands);
                Assert.Equal(SlashKind.Local, help.Kind);
                Assert.Contains("/summary — Retell briefly", help.Text);

                Assert.Equal(SlashKind.Local, SlashCommands.Resolve("/none", commands).Kind);
                Assert.Equal(SlashKind.None, SlashCommands.Resolve("an ordinary question", commands).Kind);
                Assert.Equal(SlashKind.None, SlashCommands.Resolve("/home/user/file.txt show", commands).Kind);
                Assert.Equal(SlashKind.None, SlashCommands.Resolve("// comment", commands).Kind);
                Assert.Equal(SlashKind.None, SlashCommands.Resolve("/ space", commands).Kind);
            }
        }
    }

    public class PromptTests
    {
        [Fact]
        public void Pilot_priority_block_appears_only_when_extra_capabilities_are_on()
        {
            var plain = ChatPrompts.System(TestProfiles.Pilotlike(), null);
            Assert.DoesNotContain("Source priority", plain);

            var full = ChatPrompts.System(TestProfiles.Pilotlike(), "Answer briefly", new PromptCapabilities
            {
                FileFolders = new[] { "C:\\Work" },
                Web = true,
                Extensions = true,
                UserInstructions = "CPE - chief project engineer",
            });

            Assert.Contains("Source priority", full);
            Assert.Contains("with the tools of Pilot", full);
            Assert.Contains("assistant inside Pilot", full);
            Assert.Contains("C:\\Work", full);
            Assert.Contains("web_fetch", full);
            Assert.Contains("CPE", full);
            Assert.Contains("Answer briefly", full);
            Assert.DoesNotContain("Source priority", ChatPrompts.System(TestProfiles.Pilotlike(), null, new PromptCapabilities()));
        }
    }

    public class ModelListTests
    {
        private static BuiltInAgentSettings Settings() => new BuiltInAgentSettings { BaseUrl = "https://api.example.test/v1/", ApiKey = "sk-secret" };

        [Theory]
        [InlineData("{\"data\":[{\"id\":\"gpt-b\"},{\"id\":\"GPT-a\"},{\"id\":\"gpt-b\"}]}", new[] { "GPT-a", "gpt-b" })]
        [InlineData("{\"models\":[{\"name\":\"llama3\"},{\"model\":\"qwen\"}]}", new[] { "llama3", "qwen" })]
        [InlineData("[\"m2\",\"m1\"]", new[] { "m1", "m2" })]
        [InlineData("{\"nothing\":1}", new string[0])]
        public void Different_response_shapes_are_understood(string json, string[] expected) =>
            Assert.Equal(expected, OpenAiChatClient.ParseModels(JToken.Parse(json)).ToArray());

        [Fact]
        public async Task Models_are_requested_next_to_chat_completions_with_the_key()
        {
            var handler = new FakeHandler((i, r, b) => FakeHandler.Json(HttpStatusCode.OK, "{\"data\":[{\"id\":\"m1\"}]}"));

            var models = await new OpenAiChatClient(new HttpClient(handler), Settings()).ListModelsAsync(CancellationToken.None);

            Assert.Equal(new[] { "m1" }, models.ToArray());
            Assert.Equal("https://api.example.test/v1/models", handler.Requests[0].RequestUri.ToString());
            Assert.Equal("Bearer sk-secret", handler.Requests[0].Headers.Authorization.ToString());
        }

        [Fact]
        public async Task Missing_models_endpoint_gives_a_manual_entry_hint_without_leaking_the_key()
        {
            var handler = new FakeHandler((i, r, b) => FakeHandler.Json(HttpStatusCode.NotFound, "{\"error\":\"no such address\"}"));

            var ex = await Assert.ThrowsAsync<AgentException>(() => new OpenAiChatClient(new HttpClient(handler), Settings()).ListModelsAsync(CancellationToken.None));

            Assert.Contains("404", ex.Message);
            Assert.DoesNotContain("sk-secret", ex.Message);
        }

        [Fact]
        public void Presets_have_unique_names_and_valid_addresses()
        {
            var presets = ProviderPreset.All;
            Assert.Equal(presets.Count, presets.Select(p => p.Name).Distinct().Count());
            Assert.All(presets, p => OpenAiChatClient.EndpointOf(p.BaseUrl));
        }
    }
}
