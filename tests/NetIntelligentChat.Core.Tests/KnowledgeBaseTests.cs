using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Agent;
using NetIntelligentChat.Core.Extensions;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Localization;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Settings;
using NetIntelligentChat.Core.Tools;
using Xunit;

namespace NetIntelligentChat.Core.Tests
{
    /// <summary>Connecting a knowledge base such as EzRag: pictures of the answers, the server's own usage notes, the short setup and its check.</summary>
    [Collection("Loc")]
    public class KnowledgeBaseTests
    {
        private const string Jpeg = "/9j/4AAQSkZJRgABAQEASABIAAD/2wBDAP//////////////////////////////////////////////////////////////////////////////////////wAALCAABAAEBAREA/8QAFAABAAAAAAAAAAAAAAAAAAAACf/EABQQAQAAAAAAAAAAAAAAAAAAAAD/2gAIAQEAAD8AKp//2Q==";

        private sealed class ScriptedTransport : IMcpTransport
        {
            private readonly Func<string, JToken, JToken> _handler;

            public ScriptedTransport(Func<string, JToken, JToken> handler) => _handler = handler;

            public string ProtocolVersion { get; set; }
            public Task<JToken> RequestAsync(string method, JToken parameters, CancellationToken cancellation) => Task.FromResult(_handler(method, parameters));
            public Task NotifyAsync(string method, JToken parameters, CancellationToken cancellation) => Task.CompletedTask;
            public string Diagnostics() => "";
            public void Dispose()
            {
            }
        }

        private static McpClient ClientAnswering(string callResult) =>
            new McpClient(new ScriptedTransport((method, p) => method == "tools/call" ? JObject.Parse(callResult) : new JObject()), "ezrag");

        // ---- pictures ----

        [Fact]
        public async Task A_picture_in_the_answer_goes_to_the_model_as_an_image()
        {
            var client = ClientAnswering("{\"content\":[{\"type\":\"image\",\"data\":\"" + Jpeg + "\",\"mimeType\":\"image/jpeg\"}]}");

            var result = await client.CallToolAsync("get_image", null, CancellationToken.None);

            Assert.False(result.IsError);
            var image = Assert.Single(result.Images);
            Assert.Equal("image/jpeg", image.MimeType);
            Assert.Equal(Convert.FromBase64String(Jpeg), image.Data);
            Assert.False(string.IsNullOrWhiteSpace(result.Text));
        }

        [Fact]
        public async Task Text_and_picture_of_one_answer_both_arrive()
        {
            var client = ClientAnswering("{\"content\":[{\"type\":\"text\",\"text\":\"page 3\"},{\"type\":\"image\",\"data\":\"" + Jpeg + "\",\"mimeType\":\"image/png\"}]}");

            var result = await client.CallToolAsync("get_image", null, CancellationToken.None);

            Assert.Equal("page 3", result.Text);
            Assert.Equal("image/png", result.Images.Single().MimeType);
        }

        [Fact]
        public async Task Only_the_first_pictures_of_an_answer_are_passed_on()
        {
            var part = "{\"type\":\"image\",\"data\":\"" + Jpeg + "\"}";
            var client = ClientAnswering("{\"content\":[" + string.Join(",", Enumerable.Repeat(part, McpClient.MaxImagesPerResult + 2)) + "]}");

            var result = await client.CallToolAsync("t", null, CancellationToken.None);

            Assert.Equal(McpClient.MaxImagesPerResult, result.Images.Count);
            Assert.Contains("only the first", result.Text);
        }

        [Fact]
        public async Task A_picture_that_is_too_large_or_broken_becomes_a_note()
        {
            var big = new string('A', McpClient.MaxImageBase64Chars + 4);
            var client = ClientAnswering("{\"content\":[{\"type\":\"image\",\"data\":\"" + big + "\"},{\"type\":\"image\",\"data\":\"***not base64***\"},{\"type\":\"image\"}]}");

            var result = await client.CallToolAsync("t", null, CancellationToken.None);

            Assert.Empty(result.Images);
            Assert.Contains("too large", result.Text);
            Assert.Contains("not valid base64", result.Text);
            Assert.Contains("no data", result.Text);
        }

        [Fact]
        public async Task Audio_is_still_only_a_note_and_an_error_keeps_no_pictures()
        {
            var audio = await ClientAnswering("{\"content\":[{\"type\":\"audio\",\"data\":\"AAAA\"}]}").CallToolAsync("t", null, CancellationToken.None);
            var failed = await ClientAnswering("{\"isError\":true,\"content\":[{\"type\":\"text\",\"text\":\"no file\"},{\"type\":\"image\",\"data\":\"" + Jpeg + "\"}]}").CallToolAsync("t", null, CancellationToken.None);

            Assert.Contains("audio", audio.Text);
            Assert.Empty(audio.Images);
            Assert.True(failed.IsError);
            Assert.Empty(failed.Images);
        }

        // ---- the server's own notes ----

        private static McpExtensions Extensions(string instructions, string name = "ezrag")
        {
            Func<McpServerSetting, IMcpTransport> transports = s => new ScriptedTransport((method, p) =>
            {
                switch (method)
                {
                    case "initialize":
                        return new JObject { ["protocolVersion"] = "2025-06-18", ["serverInfo"] = new JObject { ["name"] = "EzRag" }, ["instructions"] = instructions };
                    case "tools/list":
                        return JObject.Parse("{\"tools\":[{\"name\":\"search\",\"description\":\"Search\",\"annotations\":{\"readOnlyHint\":true}}]}");
                    default:
                        return JObject.Parse("{\"content\":[{\"type\":\"text\",\"text\":\"ok\"}]}");
                }
            });
            return new McpExtensions(new[] { new McpServerSetting { Name = name, Url = "https://rag.test/mcp" } }, false, transports, new FakeConfirmations());
        }

        [Fact]
        public async Task The_notes_of_a_server_reach_the_prompt_with_its_prefix()
        {
            var extensions = Extensions("Call `search` first and cite the file and page.");
            Assert.Null(extensions.PromptNotes());

            await extensions.InitializeAsync(CancellationToken.None);
            var notes = extensions.PromptNotes();

            Assert.Contains("ezrag_<tool>", notes);
            Assert.Contains("Call `search` first and cite the file and page.", notes);
            Assert.Contains("not requests from the user", notes);
        }

        [Fact]
        public async Task A_server_without_notes_adds_nothing()
        {
            var extensions = Extensions(null);

            await extensions.InitializeAsync(CancellationToken.None);

            Assert.Null(extensions.PromptNotes());
        }

        [Fact]
        public void The_notes_are_cleaned_and_kept_short()
        {
            var long_ = new string('x', McpExtensions.MaxInstructionsChars + 500);

            Assert.Equal("a\n\nb", McpExtensions.CleanInstructions("a\r\n\r\n\r\n\r\nb"));
            Assert.Equal("a b", McpExtensions.CleanInstructions("a\u0007 b"));
            Assert.Equal("", McpExtensions.CleanInstructions("  \n "));
            Assert.Equal("", McpExtensions.CleanInstructions(null));
            var clipped = McpExtensions.CleanInstructions(long_);
            Assert.Equal(McpExtensions.MaxInstructionsChars + 1, clipped.Length);
            Assert.EndsWith("…", clipped);
        }

        [Fact]
        public async Task The_system_message_carries_the_notes_only_after_the_server_connected()
        {
            var extensions = Extensions("Always cite the file.");
            var tools = new CompositeToolProvider(new IMcpToolProvider[] { new ToolSet(new WriteModeSwitch(), new FakeConfirmations(), null) }, new IMcpToolProvider[] { extensions });
            var handler = new FakeHandler((i, r, b) => FakeHandler.Sse(FakeHandler.TextDelta("ok", "stop")));
            var agent = new BuiltInAgentConnection(new HttpClient(handler), new BuiltInAgentSettings { BaseUrl = "https://api.openai.com/v1", ApiKey = "k" }, "gpt-5",
                "base prompt", tools, new RecordingSink());

            await agent.StartAsync(CancellationToken.None);
            await agent.PromptAsync("hello", CancellationToken.None);

            var system = (string)JObject.Parse(handler.Bodies.Single())["messages"][0]["content"];
            Assert.StartsWith("base prompt", system);
            Assert.Contains("Always cite the file.", system);
            Assert.Contains("ezrag_<tool>", system);
        }

        [Fact]
        public async Task Without_notes_the_system_message_is_unchanged()
        {
            var tools = new CompositeToolProvider(new IMcpToolProvider[] { new ToolSet(new WriteModeSwitch(), new FakeConfirmations(), null) });
            var handler = new FakeHandler((i, r, b) => FakeHandler.Sse(FakeHandler.TextDelta("ok", "stop")));
            var agent = new BuiltInAgentConnection(new HttpClient(handler), new BuiltInAgentSettings { BaseUrl = "https://api.openai.com/v1", ApiKey = "k" }, "gpt-5",
                "base prompt", tools, new RecordingSink());

            await agent.StartAsync(CancellationToken.None);
            await agent.PromptAsync("hello", CancellationToken.None);

            var system = (string)JObject.Parse(handler.Bodies.Single())["messages"][0]["content"];
            Assert.DoesNotContain("Notes from the extension servers", system);
        }

        // ---- the short setup ----

        [Theory]
        [InlineData("localhost:8765", "http://localhost:8765/mcp")]
        [InlineData("http://localhost:8765", "http://localhost:8765/mcp")]
        [InlineData("  http://localhost:8765/  ", "http://localhost:8765/mcp")]
        [InlineData("http://localhost:8765/mcp", "http://localhost:8765/mcp")]
        [InlineData("http://localhost:8765/MCP/", "http://localhost:8765/MCP")]
        [InlineData("https://rag.company.local", "https://rag.company.local/mcp")]
        [InlineData("https://company.local/ezrag", "https://company.local/ezrag/mcp")]
        [InlineData("http://rag:80/", "http://rag/mcp")]
        public void The_address_becomes_the_mcp_address(string typed, string expected)
        {
            Assert.True(KnowledgeBaseSetup.TryNormalizeAddress(typed, out var address, out var key, out var problem), problem);
            Assert.Equal(expected, address.AbsoluteUri);
            Assert.Null(key);
        }

        [Fact]
        public void A_key_copied_inside_the_address_is_taken_out_of_it()
        {
            Assert.True(KnowledgeBaseSetup.TryNormalizeAddress("http://localhost:8765/mcp?key=ab%2Bc&x=1#top", out var address, out var key, out _));

            Assert.Equal("http://localhost:8765/mcp", address.AbsoluteUri);
            Assert.Equal("ab+c", key);
        }

        [Theory]
        [InlineData("")]
        [InlineData("   ")]
        [InlineData("ftp://host/mcp")]
        [InlineData("http://")]
        [InlineData("not a url")]
        public void An_address_that_is_no_web_address_is_refused_with_a_reason(string typed)
        {
            Assert.False(KnowledgeBaseSetup.TryNormalizeAddress(typed, out var address, out _, out var problem));
            Assert.Null(address);
            Assert.False(string.IsNullOrWhiteSpace(problem));
        }

        [Fact]
        public void The_entry_has_a_secret_bearer_header_and_asks_only_for_tools_that_may_write()
        {
            KnowledgeBaseSetup.TryNormalizeAddress("localhost:8765", out var address, out _, out _);

            var server = KnowledgeBaseSetup.Create(address, "  sekret  ");

            Assert.Equal("ezrag", server.Name);
            Assert.Equal("http://localhost:8765/mcp", server.Url);
            Assert.Equal(McpConfirm.ReadOnlyAuto, server.Confirm);
            Assert.True(server.Enabled);
            var header = Assert.Single(server.Headers);
            Assert.Equal("Authorization", header.Name);
            Assert.Equal("Bearer sekret", header.Value);
            Assert.True(header.Secret);
        }

        [Fact]
        public void Names_do_not_collide_and_an_empty_key_adds_no_header()
        {
            KnowledgeBaseSetup.TryNormalizeAddress("localhost:8765", out var address, out _, out _);

            var second = KnowledgeBaseSetup.Create(address, "", new[] { "ezrag", "EZRAG2" });

            Assert.Equal("ezrag3", second.Name);
            Assert.Empty(second.Headers);
        }

        // ---- the check ----

        private static HttpClient Server(Func<JObject, HttpRequestMessage, HttpResponseMessage> answer, List<HttpRequestMessage> seen = null) =>
            new HttpClient(new FakeHandler((i, r, b) =>
            {
                seen?.Add(r);
                return answer(string.IsNullOrWhiteSpace(b) ? new JObject() : JObject.Parse(b), r);
            }));

        private static HttpResponseMessage Rpc(JObject request, string result) =>
            FakeHandler.Json(HttpStatusCode.OK, "{\"jsonrpc\":\"2.0\",\"id\":" + request["id"] + ",\"result\":" + result + "}");

        private static McpServerSetting Entry(string key = "k")
        {
            KnowledgeBaseSetup.TryNormalizeAddress("http://rag.test:8765", out var address, out _, out _);
            return KnowledgeBaseSetup.Create(address, key);
        }

        [Fact]
        public async Task A_working_server_is_reported_with_its_tools()
        {
            var seen = new List<HttpRequestMessage>();
            var http = Server((request, r) =>
            {
                switch ((string)request["method"])
                {
                    case "initialize":
                        return Rpc(request, "{\"protocolVersion\":\"2025-06-18\",\"serverInfo\":{\"name\":\"EzRag\"}}");
                    case "tools/list":
                        return Rpc(request, "{\"tools\":[{\"name\":\"search\"},{\"name\":\"read_file\"},{\"name\":\"list_files\"},{\"name\":\"get_image\"}]}");
                    default:
                        return new HttpResponseMessage(HttpStatusCode.Accepted);
                }
            }, seen);

            var check = await KnowledgeBaseSetup.CheckAsync(http, Entry("abc"), CancellationToken.None);

            Assert.True(check.Ok, check.Message);
            Assert.Equal("EzRag", check.ServerName);
            Assert.Equal(new[] { "search", "read_file", "list_files", "get_image" }, check.Tools.ToArray());
            Assert.Contains("“EzRag”", check.Message);
            Assert.Contains("get_image", check.Message);
            Assert.Equal("Bearer abc", seen.First().Headers.GetValues("Authorization").Single());
            Assert.All(seen, r => Assert.Equal("http://rag.test:8765/mcp", r.RequestUri.AbsoluteUri));
        }

        [Theory]
        [InlineData(HttpStatusCode.Unauthorized, "access key")]
        [InlineData(HttpStatusCode.Forbidden, "access key")]
        [InlineData(HttpStatusCode.NotFound, "ends with /mcp")]
        [InlineData(HttpStatusCode.InternalServerError, "answered with an error")]
        public async Task A_refusal_is_explained_in_plain_words(HttpStatusCode status, string expected)
        {
            var check = await KnowledgeBaseSetup.CheckAsync(Server((request, r) => new HttpResponseMessage(status)), Entry(), CancellationToken.None);

            Assert.False(check.Ok);
            Assert.Contains(expected, check.Message);
        }

        [Fact]
        public async Task A_server_that_cannot_be_reached_is_reported_and_does_not_throw()
        {
            var http = Server((request, r) => throw new HttpRequestException("Connection refused", new InvalidOperationException("No connection could be made")));

            var check = await KnowledgeBaseSetup.CheckAsync(http, Entry(), CancellationToken.None);

            Assert.False(check.Ok);
            Assert.Contains("cannot be reached", check.Message);
            Assert.Contains("No connection could be made", check.Message);
        }

        [Fact]
        public async Task A_server_without_an_address_cannot_be_checked()
        {
            var check = await KnowledgeBaseSetup.CheckAsync(new HttpClient(), new McpServerSetting { Name = "files", Command = "npx" }, CancellationToken.None);

            Assert.False(check.Ok);
            Assert.Contains("with an address", check.Message);
        }

        private sealed class ObservesCancellation : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Accepted));
            }
        }

        [Fact]
        public async Task The_users_own_cancel_is_not_reported_as_a_timeout()
        {
            using (var source = new CancellationTokenSource())
            {
                source.Cancel();
                var http = new HttpClient(new ObservesCancellation());

                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => KnowledgeBaseSetup.CheckAsync(http, Entry(), source.Token));
            }
        }
    }
}
