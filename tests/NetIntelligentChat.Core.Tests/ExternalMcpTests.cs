using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Extensions;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Settings;
using NetIntelligentChat.Core.Tools;
using Xunit;

namespace NetIntelligentChat.Core.Tests
{
    public sealed class ExternalMcpTests
    {
        private sealed class FakeTools : IMcpToolProvider
        {
            public readonly List<string> Calls = new List<string>();

            public event EventHandler ToolsChanged
            {
                add { }
                remove { }
            }

            public IReadOnlyList<McpToolDefinition> ListTools() => new[]
            {
                new McpToolDefinition("get_test_model", "Reads the test model", new JObject { ["type"] = "object", ["properties"] = new JObject() }, true),
                new McpToolDefinition("set_test_model", "Changes the test model", new JObject { ["type"] = "object", ["properties"] = new JObject() }, false),
            };

            public Task<McpToolResult> CallAsync(string name, JObject arguments, CancellationToken cancellation)
            {
                Calls.Add(name);
                if (name == "get_test_model")
                    return Task.FromResult(McpToolResult.Ok(new JObject { ["name"] = name, ["value"] = 42 }));
                return Task.FromResult(McpToolResult.Error("unknown tool: " + name));
            }
        }

        private sealed class PendingConfirmations : IConfirmationService
        {
            public readonly TaskCompletionSource<ConfirmationRequest> Requested = new TaskCompletionSource<ConfirmationRequest>(TaskCreationOptions.RunContinuationsAsynchronously);
            public readonly TaskCompletionSource<bool> Completed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            public int Requests;

            public async Task<ConfirmationDecision> RequestAsync(ConfirmationRequest request, TimeSpan timeout, CancellationToken cancellation)
            {
                Interlocked.Increment(ref Requests);
                Requested.TrySetResult(request);
                var decision = new TaskCompletionSource<ConfirmationDecision>(TaskCreationOptions.RunContinuationsAsynchronously);
                using (cancellation.Register(() => decision.TrySetResult(ConfirmationDecision.Cancelled)))
                {
                    try
                    {
                        return await decision.Task.ConfigureAwait(false);
                    }
                    finally
                    {
                        Completed.TrySetResult(cancellation.IsCancellationRequested);
                    }
                }
            }
        }

        private sealed class SlowTools : IMcpToolProvider
        {
            private readonly object _gate = new object();
            private int _active;
            private int _maxActive;
            private int _calls;

            public readonly TaskCompletionSource<bool> Entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            public readonly TaskCompletionSource<bool> Release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            public int MaxActive
            {
                get
                {
                    lock (_gate)
                        return _maxActive;
                }
            }

            public int Calls
            {
                get
                {
                    lock (_gate)
                        return _calls;
                }
            }

            public event EventHandler ToolsChanged
            {
                add { }
                remove { }
            }

            public IReadOnlyList<McpToolDefinition> ListTools() => new[]
            {
                new McpToolDefinition("slow_tool", "Waits until released", new JObject { ["type"] = "object", ["properties"] = new JObject() }, true),
            };

            public async Task<McpToolResult> CallAsync(string name, JObject arguments, CancellationToken cancellation)
            {
                lock (_gate)
                {
                    _calls++;
                    _active++;
                    if (_active > _maxActive)
                        _maxActive = _active;
                }
                Entered.TrySetResult(true);
                try
                {
                    await Release.Task.WaitAsync(cancellation).ConfigureAwait(false);
                    return McpToolResult.Ok(new JObject { ["ok"] = true });
                }
                finally
                {
                    lock (_gate)
                        _active--;
                }
            }
        }

        [Fact]
        public void External_mcp_is_off_by_default_and_the_port_is_normalized()
        {
            var settings = new ChatSettings();

            Assert.False(settings.ExternalMcp.Enabled);
            Assert.Equal(ExternalMcpSettings.DefaultPort, settings.ExternalMcp.Port);
            Assert.Equal("http://127.0.0.1:37500/mcp", ExternalMcpSettings.Endpoint(ExternalMcpSettings.DefaultPort));
            Assert.Equal(ExternalMcpSettings.DefaultPort, ExternalMcpSettings.NormalizePort(1));
            Assert.Equal(ExternalMcpSettings.DefaultPort, ExternalMcpSettings.NormalizePort(70000));
            Assert.Equal(41000, ExternalMcpSettings.NormalizePort(41000));
            Assert.Equal("http://127.0.0.1:37500/mcp", ExternalMcpSettings.Endpoint(80));
        }

        [Fact]
        public void External_mcp_setting_round_trips_and_old_or_damaged_files_are_normalized()
        {
            using (var dir = new TempDirectory())
            {
                var path = Path.Combine(dir.Path, "settings.json");
                var store = new ChatSettingsStore(path, new PlainSecretProtector());
                var settings = new ChatSettings();
                settings.ExternalMcp.Enabled = true;
                settings.ExternalMcp.Port = 41000;
                store.Save(settings);

                var loaded = store.Load();

                Assert.True(loaded.ExternalMcp.Enabled);
                Assert.Equal(41000, loaded.ExternalMcp.Port);
                Assert.True(loaded.Clone().ExternalMcp.Enabled);

                File.WriteAllText(path, "{\"EngineId\":\"builtin\"}");
                var old = store.Load();
                Assert.False(old.ExternalMcp.Enabled);
                Assert.Equal(ExternalMcpSettings.DefaultPort, old.ExternalMcp.Port);

                File.WriteAllText(path, "{\"ExternalMcp\":{\"Enabled\":true,\"Port\":80}}");
                var damaged = store.Load();
                Assert.True(damaged.ExternalMcp.Enabled);
                Assert.Equal(ExternalMcpSettings.DefaultPort, damaged.ExternalMcp.Port);

                File.WriteAllText(path, "{\"ExternalMcp\":null}");
                var missing = store.Load();
                Assert.NotNull(missing.ExternalMcp);
                Assert.False(missing.ExternalMcp.Enabled);
                Assert.Equal(ExternalMcpSettings.DefaultPort, missing.ExternalMcp.Port);
            }
        }

        [Fact]
        public async Task Http_server_completes_the_handshake_and_serves_tools()
        {
            var tools = new FakeTools();
            using var server = new McpHttpServer(tools, "test-server", "1.2.3", "test instructions");
            server.Start(0);
            Assert.True(server.IsRunning);
            var endpoint = server.Endpoint;
            Assert.Equal("http://127.0.0.1:" + server.Port + "/mcp", endpoint);
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };

            var init = await PostAsync(http, endpoint, new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = 1,
                ["method"] = "initialize",
                ["params"] = new JObject
                {
                    ["protocolVersion"] = "2025-06-18",
                    ["capabilities"] = new JObject(),
                    ["clientInfo"] = new JObject { ["name"] = "test-client", ["version"] = "1" },
                },
            });
            Assert.Equal(HttpStatusCode.OK, init.Status);
            Assert.Equal("application/json", init.ContentType);
            Assert.False(init.HasSession);
            var initJson = JObject.Parse(init.Body);
            Assert.Equal("test-server", (string)initJson["result"]?["serverInfo"]?["name"]);
            Assert.Equal("1.2.3", (string)initJson["result"]?["serverInfo"]?["version"]);
            Assert.Equal("2025-06-18", (string)initJson["result"]?["protocolVersion"]);
            Assert.Equal("test instructions", (string)initJson["result"]?["instructions"]);
            Assert.False((bool)initJson["result"]?["capabilities"]?["tools"]?["listChanged"]);

            var notification = await PostRawAsync(http, endpoint, "{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}");
            Assert.Equal(HttpStatusCode.Accepted, notification.Status);
            Assert.Equal("", notification.Body);

            var list = await PostAsync(http, endpoint, new JObject { ["jsonrpc"] = "2.0", ["id"] = 2, ["method"] = "tools/list" });
            Assert.Equal(HttpStatusCode.OK, list.Status);
            var definitions = (JArray)JObject.Parse(list.Body)["result"]["tools"];
            Assert.Equal(2, definitions.Count);
            Assert.Equal("get_test_model", (string)definitions[0]["name"]);
            Assert.True((bool)definitions[0]["annotations"]["readOnlyHint"]);
            Assert.False((bool)definitions[1]["annotations"]["readOnlyHint"]);

            var call = await PostAsync(http, endpoint, new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = 3,
                ["method"] = "tools/call",
                ["params"] = new JObject { ["name"] = "get_test_model", ["arguments"] = new JObject() },
            });
            Assert.Equal(HttpStatusCode.OK, call.Status);
            var content = (JArray)JObject.Parse(call.Body)["result"]["content"];
            Assert.Contains("get_test_model", (string)content[0]["text"]);
            Assert.Contains("42", (string)content[0]["text"]);
            Assert.Equal(new[] { "get_test_model" }, tools.Calls.ToArray());

            var failed = await PostAsync(http, endpoint, new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = 4,
                ["method"] = "tools/call",
                ["params"] = new JObject { ["name"] = "set_test_model", ["arguments"] = new JObject() },
            });
            Assert.Equal(HttpStatusCode.OK, failed.Status);
            Assert.True((bool)JObject.Parse(failed.Body)["result"]["isError"]);
            Assert.Equal(new[] { "get_test_model", "set_test_model" }, tools.Calls.ToArray());
        }

        [Fact]
        public async Task Http_server_supports_batches_and_reports_json_rpc_errors()
        {
            using var server = new McpHttpServer(new FakeTools(), "test-server", "1.0");

            server.Start(0);
            var endpoint = server.Endpoint;
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };

            var batch = await PostRawAsync(http, endpoint,
                "[{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\"},{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}]");
            Assert.Equal(HttpStatusCode.OK, batch.Status);
            var responses = JArray.Parse(batch.Body);
            var single = Assert.Single(responses);
            Assert.Equal(1, (int)single["id"]);
            Assert.NotNull(single["result"]);

            var notificationsOnly = await PostRawAsync(http, endpoint, "[{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}]");
            Assert.Equal(HttpStatusCode.Accepted, notificationsOnly.Status);
            Assert.Equal("", notificationsOnly.Body);

            var emptyBatch = await PostRawAsync(http, endpoint, "[]");
            Assert.Equal(HttpStatusCode.BadRequest, emptyBatch.Status);
            Assert.Equal(-32600, (int)JObject.Parse(emptyBatch.Body)["error"]["code"]);

            var parseError = await PostRawAsync(http, endpoint, "{");
            Assert.Equal(HttpStatusCode.BadRequest, parseError.Status);
            Assert.Equal(-32700, (int)JObject.Parse(parseError.Body)["error"]["code"]);
            Assert.Equal(JTokenType.Null, JObject.Parse(parseError.Body)["id"].Type);

            var notAnObject = await PostRawAsync(http, endpoint, "\"text\"");
            Assert.Equal(HttpStatusCode.BadRequest, notAnObject.Status);
            Assert.Equal(-32600, (int)JObject.Parse(notAnObject.Body)["error"]["code"]);

            var noMethod = await PostRawAsync(http, endpoint, "{\"jsonrpc\":\"2.0\",\"id\":7}");
            Assert.Equal(HttpStatusCode.OK, noMethod.Status);
            Assert.Equal(-32600, (int)JObject.Parse(noMethod.Body)["error"]["code"]);
            Assert.Equal(7, (int)JObject.Parse(noMethod.Body)["id"]);
        }

        [Fact]
        public async Task Http_server_accepts_only_the_loopback_host_and_no_cross_origin_requests()
        {
            using var server = new McpHttpServer(new FakeTools(), "test-server", "1.0");

            server.Start(0);
            var endpoint = server.Endpoint;
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };

            using (var get = await http.GetAsync(endpoint))
            {
                Assert.Equal(HttpStatusCode.MethodNotAllowed, get.StatusCode);
                Assert.Contains("POST", get.Content.Headers.Allow);
            }
            using (var wrongPath = await http.PostAsync("http://127.0.0.1:" + server.Port + "/other", new StringContent("{}", Encoding.UTF8, "application/json")))
                Assert.Equal(HttpStatusCode.NotFound, wrongPath.StatusCode);
            using (var options = await http.SendAsync(new HttpRequestMessage(HttpMethod.Options, endpoint)))
            {
                Assert.Equal(HttpStatusCode.NoContent, options.StatusCode);
                Assert.Contains("POST", options.Content.Headers.Allow);
            }
            using (var delete = await http.DeleteAsync(endpoint))
                Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);

            var foreignHost = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new StringContent("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\"}", Encoding.UTF8, "application/json"),
            };
            foreignHost.Headers.Host = "evil.example:" + server.Port;
            using (var response = await http.SendAsync(foreignHost))
                Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);

            var origin = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new StringContent("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\"}", Encoding.UTF8, "application/json"),
            };
            origin.Headers.Add("Origin", "http://evil.example");
            using (var response = await http.SendAsync(origin))
                Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);

            var localhost = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new StringContent("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\"}", Encoding.UTF8, "application/json"),
            };
            localhost.Headers.Host = "localhost:" + server.Port;
            using (var response = await http.SendAsync(localhost))
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
                Assert.Contains("\"result\"", await response.Content.ReadAsStringAsync());
            }
        }

        [Fact]
        public async Task Http_server_reads_chunked_and_expect_continue_requests()
        {
            using var server = new McpHttpServer(new FakeTools(), "test-server", "1.0");

            server.Start(0);
            var port = server.Port;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

            using (var client = new TcpClient())
            {
                await client.ConnectAsync(IPAddress.Loopback, port, timeout.Token);
                using var stream = client.GetStream();
                var body = "{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"ping\"}";
                var first = body.Substring(0, 11);
                var second = body.Substring(11);
                var request = "POST /mcp HTTP/1.1\r\nHost: 127.0.0.1:" + port + "\r\nContent-Type: application/json\r\nTransfer-Encoding: chunked\r\nConnection: close\r\n\r\n"
                    + first.Length.ToString("x") + "\r\n" + first + "\r\n"
                    + second.Length.ToString("x") + "\r\n" + second + "\r\n"
                    + "0\r\n\r\n";
                var bytes = Encoding.ASCII.GetBytes(request);
                await stream.WriteAsync(bytes, 0, bytes.Length, timeout.Token);
                var response = await ReadAllAsync(stream, timeout.Token);
                Assert.StartsWith("HTTP/1.1 200 OK", response);
                Assert.Contains("\"id\":7", response);
            }

            using (var client = new TcpClient())
            {
                await client.ConnectAsync(IPAddress.Loopback, port, timeout.Token);
                using var stream = client.GetStream();
                var body = "{\"jsonrpc\":\"2.0\",\"id\":8,\"method\":\"ping\"}";
                var head = "POST /mcp HTTP/1.1\r\nHost: 127.0.0.1:" + port + "\r\nContent-Type: application/json\r\nContent-Length: "
                    + Encoding.ASCII.GetByteCount(body) + "\r\nExpect: 100-continue\r\nConnection: close\r\n\r\n";
                var headBytes = Encoding.ASCII.GetBytes(head);
                await stream.WriteAsync(headBytes, 0, headBytes.Length, timeout.Token);
                var interim = await ReadHeadersAsync(stream, timeout.Token);
                Assert.Contains("100 Continue", interim);
                var bodyBytes = Encoding.ASCII.GetBytes(body);
                await stream.WriteAsync(bodyBytes, 0, bodyBytes.Length, timeout.Token);
                var response = await ReadAllAsync(stream, timeout.Token);
                Assert.StartsWith("HTTP/1.1 200 OK", response);
                Assert.Contains("\"id\":8", response);
            }
        }

        [Fact]
        public async Task Http_server_works_with_the_chats_own_http_mcp_client()
        {
            using var server = new McpHttpServer(new FakeTools(), "test-server", "1.2.3", "test instructions");

            server.Start(0);
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            using var client = new McpClient(new HttpMcpTransport(http, new Uri(server.Endpoint), null), "test-client");

            await client.InitializeAsync(CancellationToken.None);
            Assert.Equal("test-server", client.ServerName);
            Assert.Equal("test instructions", client.Instructions);
            var tools = await client.ListToolsAsync(CancellationToken.None);
            Assert.Contains(tools, t => t.Name == "get_test_model" && t.ReadOnlyHint);
            Assert.Contains(tools, t => t.Name == "set_test_model" && !t.ReadOnlyHint);
            var result = await client.CallToolAsync("get_test_model", new JObject(), CancellationToken.None);
            Assert.False(result.IsError);
            Assert.Contains("42", result.Text);
        }

        [Fact]
        public async Task Http_server_can_be_stopped_and_started_again()
        {
            using var server = new McpHttpServer(new FakeTools(), "test-server", "1.0");

            server.Start(0);
            var first = server.Port;
            Assert.True(server.IsRunning);
            server.Stop();
            Assert.False(server.IsRunning);
            Assert.Null(server.Endpoint);

            server.Start(0);
            Assert.True(server.IsRunning);
            Assert.True(server.Port > 0);
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            var ping = await PostAsync(http, server.Endpoint, new JObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "ping" });
            Assert.Equal(HttpStatusCode.OK, ping.Status);
            Assert.NotNull(JObject.Parse(ping.Body)["result"]);
            server.Stop();
            Assert.False(server.IsRunning);
            Assert.True(first > 0);
        }

        [Fact]
        public async Task Http_server_rejects_invalid_utf8_conflicting_framing_and_oversized_expect_before_continue()
        {
            using var server = new McpHttpServer(new FakeTools(), "test-server", "1.0");

            server.Start(0);
            var port = server.Port;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));

            using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) })
            {
                using var content = new ByteArrayContent(new byte[] { 0x7B, 0x22, 0xFF, 0x22, 0x7D });
                content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
                using var response = await http.PostAsync(server.Endpoint, content);
                Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
                Assert.Equal(-32700, (int)JObject.Parse(await response.Content.ReadAsStringAsync())["error"]["code"]);
            }

            using (var client = new TcpClient())
            {
                await client.ConnectAsync(IPAddress.Loopback, port, timeout.Token);
                using var stream = client.GetStream();
                var request = "POST /mcp HTTP/1.1\r\nHost: 127.0.0.1:" + port
                    + "\r\nContent-Type: application/json\r\nTransfer-Encoding: chunked\r\nContent-Length: 2\r\nConnection: close\r\n\r\n2\r\n{}\r\n0\r\n\r\n";
                var bytes = Encoding.ASCII.GetBytes(request);
                await stream.WriteAsync(bytes, 0, bytes.Length, timeout.Token);
                var response = await ReadAllAsync(stream, timeout.Token);
                Assert.StartsWith("HTTP/1.1 400 Bad Request", response);
            }

            using (var client = new TcpClient())
            {
                await client.ConnectAsync(IPAddress.Loopback, port, timeout.Token);
                using var stream = client.GetStream();
                var request = "POST /mcp HTTP/1.1\r\nHost: 127.0.0.1:" + port
                    + "\r\nContent-Type: application/json\r\nContent-Length: 5000000\r\nExpect: 100-continue\r\nConnection: close\r\n\r\n";
                var bytes = Encoding.ASCII.GetBytes(request);
                await stream.WriteAsync(bytes, 0, bytes.Length, timeout.Token);
                var response = await ReadAllAsync(stream, timeout.Token);
                Assert.StartsWith("HTTP/1.1 400 Bad Request", response);
                Assert.DoesNotContain("100 Continue", response);
            }
        }

        [Fact]
        public async Task Http_server_runs_tool_calls_one_at_a_time()
        {
            var tools = new SlowTools();
            using var server = new McpHttpServer(tools, "test-server", "1.0");

            server.Start(0);
            var endpoint = server.Endpoint;
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            var body = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"slow_tool\",\"arguments\":{}}}";

            var first = PostRawAsync(http, endpoint, body);
            await tools.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var second = PostRawAsync(http, endpoint, body);
            Assert.True(Wait.Until(() => server.ActiveToolCalls == 2, 5000), "The second tool call did not reach the server.");
            tools.Release.TrySetResult(true);

            var results = await Task.WhenAll(first, second);
            Assert.All(results, result =>
            {
                Assert.Equal(HttpStatusCode.OK, result.Status);
                var answer = JObject.Parse(result.Body);
                Assert.Contains("\"ok\":true", (string)answer["result"]["content"][0]["text"]);
            });
            Assert.Equal(1, tools.MaxActive);
            Assert.Equal(2, tools.Calls);
        }

        [Fact]
        public async Task Http_server_returns_a_busy_error_when_a_tool_call_waits_too_long()
        {
            var tools = new SlowTools();
            using var server = new McpHttpServer(tools, "test-server", "1.0", null, null, TimeSpan.FromMilliseconds(150));

            server.Start(0);
            var endpoint = server.Endpoint;
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            var first = PostRawAsync(http, endpoint, "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"slow_tool\",\"arguments\":{}}}");
            await tools.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));

            var second = await PostRawAsync(http, endpoint, "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/call\",\"params\":{\"name\":\"slow_tool\",\"arguments\":{}}}");

            Assert.Equal(HttpStatusCode.OK, second.Status);
            var busy = JObject.Parse(second.Body);
            Assert.Equal(-32002, (int)busy["error"]["code"]);
            Assert.Equal(2, (int)busy["id"]);
            Assert.Contains("busy", ((string)busy["error"]["message"]).ToLowerInvariant());
            Assert.Equal(1, tools.Calls);

            tools.Release.TrySetResult(true);
            var firstResult = await first;
            Assert.Equal(HttpStatusCode.OK, firstResult.Status);
            var answer = JObject.Parse(firstResult.Body);
            Assert.Contains("\"ok\":true", (string)answer["result"]["content"][0]["text"]);
        }

        [Fact]
        public async Task Http_server_cancels_a_tool_call_when_the_client_disconnects()
        {
            var tools = new SlowTools();
            using var server = new McpHttpServer(tools, "test-server", "1.0", null, null, TimeSpan.FromMinutes(1));

            server.Start(0);
            var port = server.Port;
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
            {
                using var client = new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback, port, timeout.Token);
                using var stream = client.GetStream();
                var body = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"slow_tool\",\"arguments\":{}}}";
                var request = "POST /mcp HTTP/1.1\r\nHost: 127.0.0.1:" + port + "\r\nContent-Type: application/json\r\nContent-Length: "
                    + Encoding.UTF8.GetByteCount(body) + "\r\nConnection: close\r\n\r\n" + body;
                var bytes = Encoding.ASCII.GetBytes(request);
                await stream.WriteAsync(bytes, 0, bytes.Length, timeout.Token);
                await tools.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
                Assert.Equal(1, server.ActiveToolCalls);

                // Abortive close (RST) is a socket error; a graceful FIN may be a half-close and must not cancel the call.
                client.Client.LingerState = new LingerOption(true, 0);
                client.Client.Close();
            }

            Assert.True(Wait.Until(() => server.ActiveToolCalls == 0, 3000), "The disconnected client's tool call still holds the tool slot.");
            tools.Release.TrySetResult(true);
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            var result = await PostRawAsync(http, server.Endpoint,
                "{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/call\",\"params\":{\"name\":\"slow_tool\",\"arguments\":{}}}");
            Assert.Equal(HttpStatusCode.OK, result.Status);
            var answer = JObject.Parse(result.Body);
            Assert.Contains("\"ok\":true", (string)answer["result"]["content"][0]["text"]);
        }

        [Fact]
        public async Task Http_server_serves_a_client_that_half_closes_after_the_request()
        {
            using var server = new McpHttpServer(new FakeTools(), "test-server", "1.0");

            server.Start(0);
            var port = server.Port;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, port, timeout.Token);
            using var stream = client.GetStream();
            var body = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\"}";
            var request = "POST /mcp HTTP/1.1\r\nHost: 127.0.0.1:" + port + "\r\nContent-Type: application/json\r\nContent-Length: "
                + Encoding.UTF8.GetByteCount(body) + "\r\nConnection: close\r\n\r\n" + body;
            var bytes = Encoding.ASCII.GetBytes(request);
            await stream.WriteAsync(bytes, 0, bytes.Length, timeout.Token);
            client.Client.Shutdown(SocketShutdown.Send);

            var response = await ReadAllAsync(stream, timeout.Token);

            Assert.StartsWith("HTTP/1.1 200 OK", response);
            Assert.Contains("get_test_model", response);
        }

        [Fact]
        public async Task Http_server_rejects_duplicate_framing_and_routing_headers()
        {
            using var server = new McpHttpServer(new FakeTools(), "test-server", "1.0");

            server.Start(0);
            var port = server.Port;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var rejected = new[]
            {
                "Host: 127.0.0.1:" + port + "\r\nContent-Type: application/json\r\nContent-Length: 2\r\nContent-Length: 3\r\n",
                "Host: 127.0.0.1:" + port + "\r\nHost: 127.0.0.1:" + port + "\r\nContent-Length: 2\r\n",
                "Host: 127.0.0.1:" + port + "\r\nTransfer-Encoding: chunked\r\nTransfer-Encoding: chunked\r\n",
            };
            foreach (var headers in rejected)
            {
                using var client = new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback, port, timeout.Token);
                using var stream = client.GetStream();
                var bytes = Encoding.ASCII.GetBytes("POST /mcp HTTP/1.1\r\n" + headers + "Connection: close\r\n\r\n{}");
                await stream.WriteAsync(bytes, 0, bytes.Length, timeout.Token);
                var response = await ReadAllAsync(stream, timeout.Token);
                Assert.StartsWith("HTTP/1.1 400 Bad Request", response);
            }

            using (var client = new TcpClient())
            {
                await client.ConnectAsync(IPAddress.Loopback, port, timeout.Token);
                using var stream = client.GetStream();
                var body = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\"}";
                var bytes = Encoding.ASCII.GetBytes("POST /mcp HTTP/1.1\r\nHost: 127.0.0.1:" + port
                    + "\r\nContent-Type: application/json\r\nContent-Length: " + Encoding.UTF8.GetByteCount(body) + "\r\nContent-Length: "
                    + Encoding.UTF8.GetByteCount(body) + "\r\nConnection: close\r\n\r\n" + body);
                await stream.WriteAsync(bytes, 0, bytes.Length, timeout.Token);
                var response = await ReadAllAsync(stream, timeout.Token);
                Assert.StartsWith("HTTP/1.1 200 OK", response);
                Assert.Contains("\"result\"", response);
            }
        }

        [Fact]
        public async Task Http_server_answers_503_when_the_connection_limit_is_reached()
        {
            using var server = new McpHttpServer(new FakeTools(), "test-server", "1.0");

            server.Start(0);
            var port = server.Port;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var idle = new List<TcpClient>();
            try
            {
                for (var i = 0; i < 16; i++)
                {
                    var client = new TcpClient();
                    await client.ConnectAsync(IPAddress.Loopback, port, timeout.Token);
                    idle.Add(client);
                }
                Assert.True(Wait.Until(() => server.ActiveConnections == 16, 5000), "The server did not accept the 16 idle connections.");
                using var busy = new TcpClient();
                await busy.ConnectAsync(IPAddress.Loopback, port, timeout.Token);
                using var stream = busy.GetStream();
                var request = Encoding.ASCII.GetBytes("POST /mcp HTTP/1.1\r\nHost: 127.0.0.1:" + port
                    + "\r\nContent-Type: application/json\r\nContent-Length: 2\r\nConnection: close\r\n\r\n{}");
                await stream.WriteAsync(request, 0, request.Length, timeout.Token);
                var response = await ReadAllAsync(stream, timeout.Token);
                Assert.StartsWith("HTTP/1.1 503 Service Unavailable", response);
            }
            finally
            {
                foreach (var client in idle)
                    client.Dispose();
            }
        }

        [Fact]
        public async Task Stopping_the_server_cancels_a_pending_write_confirmation_and_does_not_run_the_write()
        {
            var mode = new WriteModeSwitch(WriteMode.ReadWrite);
            var confirmations = new PendingConfirmations();
            var written = 0;
            var tools = new ToolSet(mode, confirmations, null, TimeSpan.FromMinutes(5))
                .Write("set_value", "Changes the value", new JObject { ["type"] = "object", ["properties"] = new JObject() },
                    args => new ConfirmationRequest { Title = "set_value", Lines = new[] { "value: 1" } },
                    (args, ct) =>
                    {
                        Interlocked.Increment(ref written);
                        return Task.FromResult<object>(new { ok = true });
                    });
            using var server = new McpHttpServer(tools, "test-server", "1.0");

            server.Start(0);
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            var call = http.PostAsync(server.Endpoint,
                new StringContent("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"set_value\",\"arguments\":{}}}", Encoding.UTF8, "application/json"));

            var request = await confirmations.Requested.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal("set_value", request.Title);
            Assert.Equal(1, Volatile.Read(ref confirmations.Requests));

            server.Stop();

            Assert.True(await confirmations.Completed.Task.WaitAsync(TimeSpan.FromSeconds(10)));
            try
            {
                using var response = await call.WaitAsync(TimeSpan.FromSeconds(10));
            }
            catch (HttpRequestException)
            {
            }
            catch (OperationCanceledException)
            {
            }
            catch (IOException)
            {
            }
            Assert.Equal(0, Volatile.Read(ref written));
            Assert.Null(server.Endpoint);
        }

        [Fact]
        public async Task External_mcp_host_starts_stops_and_retries_a_busy_port()
        {
            var tools = new FakeTools();
            using var host = new ExternalMcpHost(tools, "test-server", "1.0", "test instructions", null);
            Assert.Null(host.Endpoint);
            Assert.Null(host.Error);

            var port = FreePort();
            host.Apply(new ExternalMcpSettings { Enabled = true, Port = port });
            Assert.Equal("http://127.0.0.1:" + port + "/mcp", host.Endpoint);
            Assert.Null(host.Error);
            using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) })
            {
                var list = await PostAsync(http, host.Endpoint, new JObject { ["jsonrpc"] = "2.0", ["id"] = 1, ["method"] = "tools/list" });
                Assert.Equal(HttpStatusCode.OK, list.Status);
            }

            // Sending the same settings again keeps the running listener.
            host.Apply(new ExternalMcpSettings { Enabled = true, Port = port });
            Assert.Equal("http://127.0.0.1:" + port + "/mcp", host.Endpoint);

            host.Apply(new ExternalMcpSettings { Enabled = false, Port = port });
            Assert.Null(host.Endpoint);

            var blocker = new TcpListener(IPAddress.Loopback, 0);
            blocker.Start();
            try
            {
                var busyPort = ((IPEndPoint)blocker.LocalEndpoint).Port;
                host.Apply(new ExternalMcpSettings { Enabled = true, Port = busyPort });
                Assert.Null(host.Endpoint);
                Assert.False(string.IsNullOrEmpty(host.Error));

                host.Apply(new ExternalMcpSettings { Enabled = true, Port = busyPort });
                Assert.Null(host.Endpoint);
                Assert.False(string.IsNullOrEmpty(host.Error));
            }
            finally
            {
                blocker.Stop();
            }

            var recoveredPort = FreePort();
            host.Apply(new ExternalMcpSettings { Enabled = true, Port = recoveredPort });
            Assert.Equal("http://127.0.0.1:" + recoveredPort + "/mcp", host.Endpoint);
            Assert.Null(host.Error);

            host.Apply(new ExternalMcpSettings { Enabled = false, Port = recoveredPort });
            host.Dispose();
            Assert.Null(host.Endpoint);
        }

        private sealed class HttpResult
        {
            public HttpStatusCode Status;
            public string Body;
            public string ContentType;
            public bool HasSession;
        }

        private static async Task<HttpResult> PostAsync(HttpClient http, string url, JObject body) =>
            await PostRawAsync(http, url, body.ToString(Newtonsoft.Json.Formatting.None));

        private static async Task<HttpResult> PostRawAsync(HttpClient http, string url, string body)
        {
            using var content = new StringContent(body, Encoding.UTF8, "application/json");
            using var response = await http.PostAsync(url, content);
            return new HttpResult
            {
                Status = response.StatusCode,
                Body = await response.Content.ReadAsStringAsync(),
                ContentType = response.Content.Headers.ContentType?.MediaType,
                HasSession = response.Headers.TryGetValues("Mcp-Session-Id", out var values) && values.Any(),
            };
        }

        private static int FreePort()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        private static async Task<string> ReadHeadersAsync(NetworkStream stream, CancellationToken stop)
        {
            var bytes = new List<byte>();
            var buffer = new byte[1];
            while (true)
            {
                var read = await stream.ReadAsync(buffer, 0, 1, stop);
                if (read <= 0)
                    break;
                bytes.Add(buffer[0]);
                if (bytes.Count >= 4 && bytes[bytes.Count - 4] == 13 && bytes[bytes.Count - 3] == 10
                    && bytes[bytes.Count - 2] == 13 && bytes[bytes.Count - 1] == 10)
                    break;
            }
            return Encoding.ASCII.GetString(bytes.ToArray());
        }

        private static async Task<string> ReadAllAsync(NetworkStream stream, CancellationToken stop)
        {
            using var buffer = new MemoryStream();
            var chunk = new byte[4096];
            while (true)
            {
                var read = await stream.ReadAsync(chunk, 0, chunk.Length, stop);
                if (read <= 0)
                    break;
                buffer.Write(chunk, 0, read);
            }
            return Encoding.UTF8.GetString(buffer.ToArray());
        }
    }
}
