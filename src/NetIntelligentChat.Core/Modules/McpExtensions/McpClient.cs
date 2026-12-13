using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Rpc;
using NetIntelligentChat.Core.Settings;

namespace NetIntelligentChat.Core.Extensions
{
    /// <summary>The channel to an external MCP server: HTTP or a stdio process.</summary>
    public interface IMcpTransport : IDisposable
    {
        Task<JToken> RequestAsync(string method, JToken parameters, CancellationToken cancellation);
        Task NotifyAsync(string method, JToken parameters, CancellationToken cancellation);

        /// <summary>The protocol version agreed on at initialize (HTTP needs it in a header).</summary>
        string ProtocolVersion { get; set; }

        /// <summary>What the server reported about errors (the process's stderr). Empty for HTTP.</summary>
        string Diagnostics();
    }

    public sealed class McpRemoteTool
    {
        public string Name { get; set; }
        public string Description { get; set; }
        public JObject InputSchema { get; set; }

        /// <summary>The server marked the tool as read only (annotations.readOnlyHint).</summary>
        public bool ReadOnlyHint { get; set; }
    }

    /// <summary>An MCP client: initialize, tools/list, tools/call. Protocol version 2025-06-18; if the server differs, its version is used.</summary>
    public sealed class McpClient : IDisposable
    {
        public const string ProtocolVersion = "2025-06-18";

        private readonly IMcpTransport _transport;

        public McpClient(IMcpTransport transport, string name)
        {
            _transport = transport ?? throw new ArgumentNullException(nameof(transport));
            Name = name;
        }

        public string Name { get; }
        public string ServerName { get; private set; }
        public string Instructions { get; private set; }

        public string Diagnostics() => _transport.Diagnostics();

        public async Task InitializeAsync(CancellationToken cancellation)
        {
            var result = await _transport.RequestAsync("initialize", new JObject
            {
                ["protocolVersion"] = ProtocolVersion,
                ["capabilities"] = new JObject(),
                ["clientInfo"] = new JObject { ["name"] = "NetIntelligentChat", ["version"] = "0.1.0" },
            }, cancellation).ConfigureAwait(false);

            _transport.ProtocolVersion = (string)result?["protocolVersion"] ?? ProtocolVersion;
            ServerName = (string)result?["serverInfo"]?["name"];
            Instructions = (string)result?["instructions"];
            await _transport.NotifyAsync("notifications/initialized", null, cancellation).ConfigureAwait(false);
        }

        public async Task<List<McpRemoteTool>> ListToolsAsync(CancellationToken cancellation)
        {
            var tools = new List<McpRemoteTool>();
            string cursor = null;
            for (var page = 0; page < 20; page++)
            {
                var result = await _transport.RequestAsync("tools/list", cursor == null ? null : new JObject { ["cursor"] = cursor }, cancellation).ConfigureAwait(false);
                foreach (var tool in (result?["tools"] as JArray) ?? new JArray())
                {
                    var name = (string)tool["name"];
                    if (string.IsNullOrWhiteSpace(name))
                        continue;
                    tools.Add(new McpRemoteTool
                    {
                        Name = name,
                        Description = (string)tool["description"] ?? (string)tool["title"] ?? "",
                        InputSchema = tool["inputSchema"] as JObject ?? new JObject { ["type"] = "object", ["properties"] = new JObject() },
                        ReadOnlyHint = (bool?)tool["annotations"]?["readOnlyHint"] == true,
                    });
                }
                cursor = (string)result?["nextCursor"];
                if (string.IsNullOrEmpty(cursor))
                    break;
            }
            return tools;
        }

        /// <summary>The most pictures of one answer that are passed to the model (every picture costs thousands of tokens).</summary>
        public const int MaxImagesPerResult = 4;

        /// <summary>The largest picture (its base64 text) that is passed on: a bigger one is replaced by a note instead of filling the request.</summary>
        public const int MaxImageBase64Chars = 8000000;

        public async Task<McpToolResult> CallToolAsync(string name, JObject arguments, CancellationToken cancellation)
        {
            var result = await _transport.RequestAsync("tools/call", new JObject { ["name"] = name, ["arguments"] = arguments ?? new JObject() }, cancellation).ConfigureAwait(false);
            var text = new StringBuilder();
            var images = new List<ToolImage>();
            foreach (var part in (result?["content"] as JArray) ?? new JArray())
            {
                switch ((string)part["type"])
                {
                    case "text":
                        text.AppendLine((string)part["text"]);
                        break;
                    case "resource":
                        text.AppendLine((string)part["resource"]?["text"] ?? "[resource " + (string)part["resource"]?["uri"] + "]");
                        break;
                    case "image":
                        AddImage(part, images, text);
                        break;
                    case "audio":
                        text.AppendLine("[audio: binary content is not passed to the model]");
                        break;
                    default:
                        text.AppendLine(part.ToString(Formatting.None));
                        break;
                }
            }
            var content = text.ToString().TrimEnd();
            if (content.Length == 0 && result?["structuredContent"] != null)
                content = result["structuredContent"].ToString(Formatting.None);
            if ((bool?)result?["isError"] == true)
                return McpToolResult.Error(content.Length == 0 ? "The server returned an error without text." : content);
            if (images.Count == 0)
                return McpToolResult.Ok(content);
            return McpToolResult.OkWithImages(content.Length == 0 ? "The server answered with a picture." : content, images);
        }

        /// <summary>A picture of the answer goes to the model as an image; one that cannot be passed (too many, too large, not base64) leaves a note in the text.</summary>
        private static void AddImage(JToken part, List<ToolImage> images, StringBuilder text)
        {
            var data = (string)part["data"];
            if (string.IsNullOrEmpty(data))
            {
                text.AppendLine("[image: the server sent no data]");
                return;
            }
            if (images.Count >= MaxImagesPerResult)
            {
                text.AppendLine("[image skipped: only the first " + MaxImagesPerResult + " pictures of an answer are passed to the model]");
                return;
            }
            if (data.Length > MaxImageBase64Chars)
            {
                text.AppendLine("[image skipped: " + data.Length / 1000000 + " MB is too large to pass to the model]");
                return;
            }
            try
            {
                images.Add(new ToolImage((string)part["mimeType"], Convert.FromBase64String(data)));
            }
            catch (FormatException)
            {
                text.AppendLine("[image skipped: the data is not valid base64]");
            }
        }

        public void Dispose() => _transport.Dispose();
    }

    /// <summary>MCP over HTTP (Streamable HTTP): a POST request, a JSON answer or an SSE event stream. The server session is passed in the Mcp-Session-Id header.</summary>
    public sealed class HttpMcpTransport : IMcpTransport
    {
        /// <summary>The name of the field in <see cref="JsonRpcException.Data"/> that holds the HTTP status of a refused request.</summary>
        public const string HttpStatusField = "httpStatus";

        /// <summary>The name of the field in <see cref="JsonRpcException.Data"/> that holds the reason when the server could not be reached at all.</summary>
        public const string UnreachableField = "unreachable";

        private readonly HttpClient _http;
        private readonly Uri _url;
        private readonly IReadOnlyList<EnvVarSetting> _headers;
        private long _nextId;
        private string _sessionId;

        public HttpMcpTransport(HttpClient http, Uri url, IEnumerable<EnvVarSetting> headers)
        {
            _http = http ?? throw new ArgumentNullException(nameof(http));
            _url = url ?? throw new ArgumentNullException(nameof(url));
            _headers = (headers ?? Enumerable.Empty<EnvVarSetting>()).ToList();
        }

        public string ProtocolVersion { get; set; }

        public string Diagnostics() => "";

        public async Task<JToken> RequestAsync(string method, JToken parameters, CancellationToken cancellation)
        {
            var id = Interlocked.Increment(ref _nextId);
            using (var response = await PostAsync(JsonRpc.Request(id, method, parameters), cancellation).ConfigureAwait(false))
            {
                var session = response.Headers.TryGetValues("Mcp-Session-Id", out var values) ? values.FirstOrDefault() : null;
                if (!string.IsNullOrEmpty(session))
                    _sessionId = session;

                if (!response.IsSuccessStatusCode)
                {
                    var body = await SafeReadAsync(response).ConfigureAwait(false);
                    throw new JsonRpcException(RpcCodes.InternalError, "The MCP server answered " + (int)response.StatusCode + " " + response.ReasonPhrase + (body.Length == 0 ? "" : ": " + Truncate(body, 300)),
                        new JObject { [HttpStatusField] = (int)response.StatusCode });
                }

                var type = response.Content.Headers.ContentType?.MediaType ?? "";
                if (type.IndexOf("event-stream", StringComparison.OrdinalIgnoreCase) >= 0)
                    return await ReadStreamAsync(response, id, cancellation).ConfigureAwait(false);

                var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                return ResultOf(Find(text, id));
            }
        }

        public async Task NotifyAsync(string method, JToken parameters, CancellationToken cancellation)
        {
            using (var response = await PostAsync(JsonRpc.Notification(method, parameters), cancellation).ConfigureAwait(false))
            {
                // An answer to a notification (202) is not needed; errors here are not critical.
            }
        }

        private async Task<HttpResponseMessage> PostAsync(JObject message, CancellationToken cancellation)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, _url)
            {
                Content = new StringContent(message.ToString(Formatting.None), new UTF8Encoding(false), "application/json"),
            };
            request.Headers.Accept.ParseAdd("application/json");
            request.Headers.Accept.ParseAdd("text/event-stream");
            request.Headers.ExpectContinue = false;
            if (!string.IsNullOrEmpty(_sessionId))
                request.Headers.TryAddWithoutValidation("Mcp-Session-Id", _sessionId);
            if (!string.IsNullOrEmpty(ProtocolVersion))
                request.Headers.TryAddWithoutValidation("MCP-Protocol-Version", ProtocolVersion);
            foreach (var header in _headers)
            {
                if (!string.IsNullOrWhiteSpace(header?.Name) && header.Value != null)
                    request.Headers.TryAddWithoutValidation(header.Name.Trim(), header.Value);
            }
            try
            {
                return await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation).ConfigureAwait(false);
            }
            catch (HttpRequestException ex)
            {
                Exception reason = ex;
                while (reason.InnerException != null)
                    reason = reason.InnerException;
                throw new JsonRpcException(RpcCodes.InternalError, "Could not connect to the MCP server " + _url.Host + ": " + ex.Message,
                    new JObject { [UnreachableField] = reason.Message });
            }
        }

        private static async Task<JToken> ReadStreamAsync(HttpResponseMessage response, long id, CancellationToken cancellation)
        {
            using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
            using (var reader = new StreamReader(stream, Encoding.UTF8))
            using (cancellation.Register(() => stream.Dispose()))
            {
                var data = new StringBuilder();
                string line;
                while ((line = await reader.ReadLineAsync().ConfigureAwait(false)) != null)
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (line.Length == 0)
                    {
                        var found = TryMatch(data.ToString(), id);
                        data.Clear();
                        if (found != null)
                            return ResultOf(found);
                        continue;
                    }
                    if (line.StartsWith("data:", StringComparison.Ordinal))
                        data.Append(line.Substring(5).TrimStart()).Append('\n');
                }
                var last = TryMatch(data.ToString(), id);
                if (last != null)
                    return ResultOf(last);
            }
            throw new JsonRpcException(RpcCodes.InternalError, "The MCP server closed the stream without sending an answer.");
        }

        private static JObject TryMatch(string data, long id)
        {
            if (string.IsNullOrWhiteSpace(data))
                return null;
            try
            {
                return Find(data, id, throwIfMissing: false);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static JObject Find(string text, long id, bool throwIfMissing = true)
        {
            var token = JToken.Parse(text);
            IEnumerable<JObject> messages = token is JArray array ? array.OfType<JObject>() : new[] { (JObject)token };
            var match = messages.FirstOrDefault(m => m["id"] != null && m["method"] == null && (long?)m["id"] == id);
            if (match == null && throwIfMissing)
                throw new JsonRpcException(RpcCodes.InternalError, "The MCP server sent an answer without the needed identifier.");
            return match;
        }

        private static JToken ResultOf(JObject message)
        {
            if (message["error"] != null)
                throw JsonRpcException.FromError(message["error"]);
            return message["result"];
        }

        private static async Task<string> SafeReadAsync(HttpResponseMessage response)
        {
            // On .NET Framework a response built by a test handler or a proxy can come without any content.
            if (response.Content == null) return "";
            try
            {
                return (await response.Content.ReadAsStringAsync().ConfigureAwait(false)).Trim();
            }
            catch (Exception ex) when (ex is HttpRequestException || ex is IOException)
            {
                return "";
            }
        }

        private static string Truncate(string text, int limit) => text.Length <= limit ? text : text.Substring(0, limit) + "…";

        public void Dispose()
        {
            var session = _sessionId;
            if (string.IsNullOrEmpty(session))
                return;
            _sessionId = null;
            try
            {
                var request = new HttpRequestMessage(HttpMethod.Delete, _url);
                request.Headers.TryAddWithoutValidation("Mcp-Session-Id", session);
                foreach (var header in _headers)
                {
                    if (!string.IsNullOrWhiteSpace(header?.Name) && header.Value != null)
                        request.Headers.TryAddWithoutValidation(header.Name.Trim(), header.Value);
                }
                _http.SendAsync(request).ContinueWith(t => { var ignored = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
            }
            catch (Exception ex) when (ex is HttpRequestException || ex is InvalidOperationException || ex is ObjectDisposedException)
            {
                // The server will close the session by timeout.
            }
        }
    }

    /// <summary>MCP through a local process: JSON-RPC by lines over stdin and stdout.</summary>
    public sealed class StdioMcpTransport : IMcpTransport
    {
        private readonly EngineProcess _process;
        private readonly JsonRpcPeer _peer;

        public StdioMcpTransport(EngineLaunch launch)
        {
            _process = EngineProcess.Start(launch);
            _peer = new JsonRpcPeer(_process.Output, _process.Input);
            _peer.OnRequest = (method, parameters) => method == "ping"
                ? Task.FromResult<JToken>(new JObject())
                : throw new JsonRpcException(RpcCodes.MethodNotFound, "The method is not supported by the client: " + method);
            _peer.Start();
        }

        public string ProtocolVersion { get; set; }

        public string Diagnostics() => _process.RecentStderr();

        public Task<JToken> RequestAsync(string method, JToken parameters, CancellationToken cancellation) =>
            _peer.SendRequestAsync(method, parameters, cancellation);

        public Task NotifyAsync(string method, JToken parameters, CancellationToken cancellation)
        {
            _peer.SendNotification(method, parameters);
            return Task.CompletedTask;
        }

        public void Dispose()
        {
            _peer.Dispose();
            _process.Dispose();
        }
    }
}
