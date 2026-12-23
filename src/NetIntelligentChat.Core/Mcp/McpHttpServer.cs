using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Rpc;
using NetIntelligentChat.Core.Settings;

namespace NetIntelligentChat.Core.Mcp
{
    /// <summary>
    /// Loopback-only MCP server over Streamable HTTP: JSON-RPC over POST /mcp on 127.0.0.1.
    /// Every tool call goes through the given <see cref="IMcpToolProvider"/>, so the access mode and the confirmation cards of the chat stay in force.
    /// Stateless: no session id is issued and GET /mcp (the event stream) is not supported. Requests that are not addressed to the loopback
    /// host and browser cross-origin requests (the Origin header) are refused.
    /// At most 16 connections are served at once (the next ones get a best-effort 503, at most four of those at a time); tool calls are serialized
    /// for the whole call, including a pending confirmation card, and run on background threads, never on the application's UI thread. A queued call
    /// waits at most the tool-call wait timeout (5 seconds by default) and then gets JSON-RPC error -32002; the wait is cancelled when the connection
    /// fails with a socket error (a client that half-closes its sending side still receives the response; a graceful close is noticed only when the
    /// response write fails). The initialize result sets tools.listChanged to false: the stateless endpoint has no event stream.
    /// The listener does not authenticate local callers: any process on the machine can reach it while it runs.
    /// </summary>
    public sealed class McpHttpServer : IDisposable
    {
        private const int MaxRequestBytes = 4 * 1024 * 1024;
        private const int MaxHeaderBytes = 64 * 1024;
        private const int MaxLineBytes = 8192;
        private const int MaxConnections = 16;
        private const int MaxRejectTasks = 4;
        private const int ReadTimeoutSeconds = 30;
        private const string EndpointPath = "/mcp";
        private const string JsonContentType = "application/json; charset=utf-8";
        private const string TextContentType = "text/plain; charset=utf-8";
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);
        private static readonly TimeSpan DefaultToolCallWaitTimeout = TimeSpan.FromSeconds(5);

        /// <summary>The JSON-RPC error code of a tool call that waited too long for the previous tool call to finish.</summary>
        internal const int ToolCallBusyCode = -32002;

        private readonly McpServer _server;
        private readonly Action<string, object> _log;
        private readonly object _gate = new object();
        private readonly SemaphoreSlim _connections = new SemaphoreSlim(MaxConnections, MaxConnections);
        private readonly SemaphoreSlim _toolCalls = new SemaphoreSlim(1, 1);
        private readonly SemaphoreSlim _rejections = new SemaphoreSlim(MaxRejectTasks, MaxRejectTasks);
        private readonly TimeSpan _toolCallWaitTimeout;
        private TcpListener _listener;
        private CancellationTokenSource _stop;
        private bool _running;
        private int _port;
        private int _activeToolCalls;

        /// <param name="tools">The tool provider of the application: every call and every tool list goes through it.</param>
        /// <param name="name">The server name in the MCP handshake.</param>
        /// <param name="version">The server version in the MCP handshake.</param>
        /// <param name="instructions">The notes sent to the external agent in the handshake.</param>
        /// <param name="log">The log: the kind of event and data.</param>
        /// <param name="toolCallWaitTimeout">How long a tool call waits for the previous tool call to finish (5 seconds by default; null or a non-positive value gives the default).</param>
        public McpHttpServer(IMcpToolProvider tools, string name, string version, string instructions = null, Action<string, object> log = null, TimeSpan? toolCallWaitTimeout = null)
        {
            if (tools == null)
                throw new ArgumentNullException(nameof(tools));
            // The HTTP endpoint is stateless and has no event stream: it does not advertise tools/list change notifications.
            _server = new McpServer(tools, string.IsNullOrWhiteSpace(name) ? "app" : name, version ?? "", instructions, false);
            _log = log;
            _toolCallWaitTimeout = toolCallWaitTimeout.HasValue && toolCallWaitTimeout.Value > TimeSpan.Zero ? toolCallWaitTimeout.Value : DefaultToolCallWaitTimeout;
        }

        /// <summary>Connections currently holding one of the 16 slots (for tests and diagnostics).</summary>
        internal int ActiveConnections => MaxConnections - _connections.CurrentCount;

        /// <summary>Tool calls that are running or waiting for the previous tool call (for tests and diagnostics).</summary>
        internal int ActiveToolCalls => Volatile.Read(ref _activeToolCalls);

        /// <summary>Whether the server is listening.</summary>
        public bool IsRunning
        {
            get
            {
                lock (_gate)
                    return _running;
            }
        }

        /// <summary>The bound TCP port on 127.0.0.1 (0 before the first start).</summary>
        public int Port
        {
            get
            {
                lock (_gate)
                    return _port;
            }
        }

        /// <summary>The endpoint address (http://127.0.0.1:port/mcp), or null while the server is stopped.</summary>
        public string Endpoint
        {
            get
            {
                lock (_gate)
                    return _running ? ExternalMcpSettings.Endpoint(_port) : null;
            }
        }

        /// <summary>
        /// Starts listening on 127.0.0.1 at the given port (0 picks a free port). Throws when the port cannot be bound;
        /// the server stays stopped then.
        /// </summary>
        public void Start(int port)
        {
            string endpoint;
            int bound;
            lock (_gate)
            {
                StopCore();
                var listener = new TcpListener(IPAddress.Loopback, port);
                try
                {
                    listener.Start();
                }
                catch
                {
                    try
                    {
                        listener.Stop();
                    }
                    catch (SocketException)
                    {
                    }
                    throw;
                }
                _listener = listener;
                _port = ((IPEndPoint)listener.LocalEndpoint).Port;
                _stop = new CancellationTokenSource();
                _running = true;
                bound = _port;
                endpoint = ExternalMcpSettings.Endpoint(bound);
                var token = _stop.Token;
                var listeningPort = bound;
                _ = Task.Run(() => AcceptLoopAsync(listener, listeningPort, token));
            }
            _log?.Invoke("external-mcp-started", new { url = endpoint, port = bound });
        }

        /// <summary>Stops listening: the port is released and active connections are closed.</summary>
        public void Stop()
        {
            bool wasRunning;
            int port;
            lock (_gate)
            {
                wasRunning = _running;
                port = _port;
                StopCore();
            }
            if (wasRunning)
                _log?.Invoke("external-mcp-stopped", new { port });
        }

        public void Dispose() => Stop();

        private void StopCore()
        {
            var listener = _listener;
            var stop = _stop;
            _listener = null;
            _stop = null;
            _running = false;
            if (stop != null)
            {
                try
                {
                    stop.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
            }
            if (listener != null)
            {
                try
                {
                    listener.Stop();
                }
                catch (SocketException)
                {
                }
            }
        }

        private async Task AcceptLoopAsync(TcpListener listener, int port, CancellationToken stop)
        {
            while (!stop.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (InvalidOperationException)
                {
                    break;
                }
                catch (SocketException ex)
                {
                    if (stop.IsCancellationRequested)
                        break;
                    _log?.Invoke("external-mcp-accept-error", new { error = ex.Message });
                    break;
                }
                if (!_connections.Wait(0))
                {
                    if (_rejections.Wait(0))
                        _ = Task.Run(() => RejectBusyAsync(client, stop));
                    else
                        CloseQuietly(client);
                    continue;
                }
                _ = Task.Run(() => HandleClientAsync(client, port, stop));
            }
        }

        private async Task RejectBusyAsync(TcpClient client, CancellationToken stop)
        {
            using (client)
            {
                try
                {
                    var stream = client.GetStream();
                    using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop))
                    {
                        timeout.CancelAfter(TimeSpan.FromMilliseconds(250));
                        await WriteResponseAsync(stream, 503, "Service Unavailable", TextContentType, "Too many connections", null, timeout.Token).ConfigureAwait(false);
                        try
                        {
                            client.Client.Shutdown(SocketShutdown.Send);
                        }
                        catch (SocketException)
                        {
                        }
                        // Drain what the client has sent so closing the socket sends FIN, not RST, and the 503 response is not lost.
                        var buffer = new byte[1024];
                        while (await stream.ReadAsync(buffer, 0, buffer.Length, timeout.Token).ConfigureAwait(false) > 0)
                        {
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                }
                catch (IOException)
                {
                }
                catch (SocketException)
                {
                }
                catch (ObjectDisposedException)
                {
                }
                finally
                {
                    _rejections.Release();
                }
            }
        }

        private async Task HandleClientAsync(TcpClient client, int port, CancellationToken stop)
        {
            using (client)
            {
                try
                {
                    client.NoDelay = true;
                    var stream = client.GetStream();
                    HttpRequest request;
                    using (var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(stop))
                    {
                        readTimeout.CancelAfter(TimeSpan.FromSeconds(ReadTimeoutSeconds));
                        using (readTimeout.Token.Register(() => CloseQuietly(client)))
                            request = await ReadRequestAsync(stream, readTimeout.Token).ConfigureAwait(false);
                    }
                    if (request == null)
                    {
                        await WriteResponseAsync(stream, 400, "Bad Request", TextContentType, "Bad request", null, stop).ConfigureAwait(false);
                        return;
                    }
                    using (var requestStop = CancellationTokenSource.CreateLinkedTokenSource(stop))
                    using (requestStop.Token.Register(() => CloseQuietly(client)))
                    {
                        var watch = WatchDisconnectAsync(stream, requestStop);
                        try
                        {
                            await DispatchAsync(stream, request, port, requestStop.Token).ConfigureAwait(false);
                        }
                        finally
                        {
                            requestStop.Cancel();
                        }
                        try
                        {
                            await watch.ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                }
                catch (IOException)
                {
                }
                catch (SocketException)
                {
                }
                catch (ObjectDisposedException)
                {
                }
                catch (Exception ex)
                {
                    _log?.Invoke("external-mcp-error", new { error = ex.GetType().Name + ": " + ex.Message });
                }
                finally
                {
                    _connections.Release();
                }
            }
        }

        private static void CloseQuietly(TcpClient client)
        {
            try
            {
                client.Close();
            }
            catch (Exception)
            {
            }
        }

        /// <summary>
        /// While the request runs, cancels the request token when the connection fails (RST or another socket error).
        /// EOF is not treated as a disconnect: a client may half-close its sending side and still wait for the response; a graceful close
        /// is noticed only when writing the response fails.
        /// </summary>
        private static async Task WatchDisconnectAsync(NetworkStream stream, CancellationTokenSource requestStop)
        {
            var buffer = new byte[1];
            try
            {
                // No cancellation token here: on Windows the token-based read reports a reset connection as EOF (0), while the token-free
                // read throws IOException on a reset and returns 0 only for FIN (a half-close). Closing the socket from the request
                // token's callback still ends this read.
                while (await stream.ReadAsync(buffer, 0, 1).ConfigureAwait(false) > 0)
                {
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (IOException)
            {
                CancelQuietly(requestStop);
            }
            catch (SocketException)
            {
                CancelQuietly(requestStop);
            }
            catch (ObjectDisposedException)
            {
            }
        }

        private static void CancelQuietly(CancellationTokenSource source)
        {
            try
            {
                source.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }

        private sealed class HttpRequest
        {
            public string Method;
            public string Path;
            public Dictionary<string, string> Headers;
            public byte[] Body;
        }

        private static async Task<HttpRequest> ReadRequestAsync(NetworkStream stream, CancellationToken stop)
        {
            var chunk = new byte[4096];
            var headerEnd = -1;
            var scanned = 0;
            byte[] buffered;
            using (var head = new MemoryStream())
            {
                while (headerEnd < 0)
                {
                    var read = await stream.ReadAsync(chunk, 0, chunk.Length, stop).ConfigureAwait(false);
                    if (read <= 0)
                        return null;
                    head.Write(chunk, 0, read);
                    if (head.Length > MaxHeaderBytes)
                        return null;
                    var data = head.GetBuffer();
                    var length = (int)head.Length;
                    headerEnd = FindHeaderEnd(data, length, scanned);
                    scanned = length;
                }
                buffered = head.ToArray();
            }

            var headerText = Encoding.UTF8.GetString(buffered, 0, headerEnd);
            var lines = headerText.Split(new[] { "\r\n" }, StringSplitOptions.None);
            if (lines.Length == 0)
                return null;
            var requestLine = lines[0].Split(' ');
            if (requestLine.Length < 2 || requestLine[0].Length == 0 || requestLine[1].Length == 0)
                return null;

            var request = new HttpRequest
            {
                Method = requestLine[0].ToUpperInvariant(),
                Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
            };
            var target = requestLine[1];
            var query = target.IndexOf('?');
            if (query >= 0)
                target = target.Substring(0, query);
            request.Path = target.TrimEnd('/');
            for (var i = 1; i < lines.Length; i++)
            {
                var line = lines[i];
                var colon = line.IndexOf(':');
                if (colon <= 0)
                    continue;
                var name = line.Substring(0, colon).Trim();
                var value = line.Substring(colon + 1).Trim();
                if (name.Length == 0)
                    continue;
                string first;
                if (request.Headers.TryGetValue(name, out first))
                {
                    // Conflicting framing is refused; identical Content-Length is collapsed; routing and framing headers must not repeat.
                    if (string.Equals(name, "Content-Length", StringComparison.OrdinalIgnoreCase))
                    {
                        if (!string.Equals(first, value, StringComparison.Ordinal))
                            return null;
                        continue;
                    }
                    if (string.Equals(name, "Host", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(name, "Transfer-Encoding", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(name, "Origin", StringComparison.OrdinalIgnoreCase))
                        return null;
                    continue;
                }
                request.Headers[name] = value;
            }

            var initialLength = buffered.Length - (headerEnd + 4);
            var initial = new byte[initialLength];
            Buffer.BlockCopy(buffered, headerEnd + 4, initial, 0, initialLength);

            var chunked = false;
            string transferEncoding;
            if (request.Headers.TryGetValue("Transfer-Encoding", out transferEncoding))
            {
                // Only the single "chunked" coding is supported; lists such as "identity, chunked" are refused, as is any second framing header.
                if (!string.Equals(transferEncoding.Trim(), "chunked", StringComparison.OrdinalIgnoreCase))
                    return null;
                if (request.Headers.ContainsKey("Content-Length"))
                    return null; // both framings at once are refused
                chunked = true;
            }

            var contentLength = 0;
            string lengthText;
            if (request.Headers.TryGetValue("Content-Length", out lengthText))
            {
                if (!int.TryParse(lengthText, NumberStyles.None, CultureInfo.InvariantCulture, out contentLength)
                    || contentLength < 0
                    || contentLength > MaxRequestBytes)
                    return null;
            }

            // Only a request whose framing is valid gets the go-ahead to send its body.
            string expectation;
            if (request.Headers.TryGetValue("Expect", out expectation) && expectation.IndexOf("100-continue", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                var proceed = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
                await stream.WriteAsync(proceed, 0, proceed.Length, stop).ConfigureAwait(false);
                await stream.FlushAsync(stop).ConfigureAwait(false);
            }

            if (chunked)
            {
                request.Body = await ReadChunkedBodyAsync(stream, initial, stop).ConfigureAwait(false);
                return request.Body == null ? null : request;
            }
            if (contentLength == 0)
            {
                request.Body = new byte[0];
                return request;
            }
            if (initial.Length >= contentLength)
            {
                request.Body = new byte[contentLength];
                Buffer.BlockCopy(initial, 0, request.Body, 0, contentLength);
                return request;
            }
            var body = new byte[contentLength];
            Buffer.BlockCopy(initial, 0, body, 0, initial.Length);
            var have = initial.Length;
            while (have < contentLength)
            {
                var read = await stream.ReadAsync(body, have, contentLength - have, stop).ConfigureAwait(false);
                if (read <= 0)
                    return null;
                have += read;
            }
            request.Body = body;
            return request;
        }

        private static int FindHeaderEnd(byte[] data, int length, int scanned)
        {
            var start = Math.Max(0, scanned - 3);
            for (var i = start; i + 3 < length; i++)
            {
                if (data[i] == 13 && data[i + 1] == 10 && data[i + 2] == 13 && data[i + 3] == 10)
                    return i;
            }
            return -1;
        }

        private sealed class ChunkReader
        {
            private readonly NetworkStream _stream;
            private readonly CancellationToken _stop;
            private byte[] _buffer;
            private int _position;
            private int _count;

            public ChunkReader(NetworkStream stream, byte[] initial, CancellationToken stop)
            {
                _stream = stream;
                _stop = stop;
                _buffer = initial ?? new byte[0];
                _position = 0;
                _count = _buffer.Length;
            }

            private async Task<bool> FillAsync()
            {
                if (_position < _count)
                    return true;
                var buffer = new byte[4096];
                var read = await _stream.ReadAsync(buffer, 0, buffer.Length, _stop).ConfigureAwait(false);
                if (read <= 0)
                    return false;
                _buffer = buffer;
                _position = 0;
                _count = read;
                return true;
            }

            public async Task<int> ReadByteAsync()
            {
                if (!await FillAsync().ConfigureAwait(false))
                    return -1;
                return _buffer[_position++];
            }

            public async Task<string> ReadLineAsync()
            {
                var line = new List<byte>();
                while (true)
                {
                    var value = await ReadByteAsync().ConfigureAwait(false);
                    if (value < 0)
                        return null;
                    if (value == 10)
                    {
                        if (line.Count > 0 && line[line.Count - 1] == 13)
                            line.RemoveAt(line.Count - 1);
                        return Encoding.ASCII.GetString(line.ToArray());
                    }
                    line.Add((byte)value);
                    if (line.Count > MaxLineBytes)
                        return null;
                }
            }

            public async Task<byte[]> ReadExactAsync(int length)
            {
                var result = new byte[length];
                var filled = 0;
                while (filled < length)
                {
                    if (_position >= _count && !await FillAsync().ConfigureAwait(false))
                        return null;
                    var take = Math.Min(length - filled, _count - _position);
                    Buffer.BlockCopy(_buffer, _position, result, filled, take);
                    _position += take;
                    filled += take;
                }
                return result;
            }
        }

        private static async Task<byte[]> ReadChunkedBodyAsync(NetworkStream stream, byte[] initial, CancellationToken stop)
        {
            var reader = new ChunkReader(stream, initial, stop);
            using (var body = new MemoryStream())
            {
                while (true)
                {
                    var sizeLine = await reader.ReadLineAsync().ConfigureAwait(false);
                    if (sizeLine == null)
                        return null;
                    var extension = sizeLine.IndexOf(';');
                    if (extension >= 0)
                        sizeLine = sizeLine.Substring(0, extension);
                    int size;
                    if (!int.TryParse(sizeLine.Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out size) || size < 0)
                        return null;
                    if (size == 0)
                    {
                        while (true)
                        {
                            var trailer = await reader.ReadLineAsync().ConfigureAwait(false);
                            if (trailer == null)
                                return null;
                            if (trailer.Length == 0)
                                return body.ToArray();
                        }
                    }
                    if (body.Length + size > MaxRequestBytes)
                        return null;
                    var data = await reader.ReadExactAsync(size).ConfigureAwait(false);
                    if (data == null)
                        return null;
                    body.Write(data, 0, data.Length);
                    var terminator = await reader.ReadExactAsync(2).ConfigureAwait(false);
                    if (terminator == null || terminator[0] != 13 || terminator[1] != 10)
                        return null;
                }
            }
        }

        private async Task DispatchAsync(NetworkStream stream, HttpRequest request, int port, CancellationToken stop)
        {
            string host;
            if (!request.Headers.TryGetValue("Host", out host) || !IsLoopbackHost(host, port))
            {
                await WriteResponseAsync(stream, 403, "Forbidden", TextContentType, "Loopback only", null, stop).ConfigureAwait(false);
                return;
            }
            if (request.Headers.ContainsKey("Origin"))
            {
                await WriteResponseAsync(stream, 403, "Forbidden", TextContentType, "Cross-origin requests are not allowed", null, stop).ConfigureAwait(false);
                return;
            }
            if (string.Equals(request.Method, "OPTIONS", StringComparison.OrdinalIgnoreCase))
            {
                await WriteResponseAsync(stream, 204, "No Content", null, "", new Dictionary<string, string> { ["Allow"] = "POST, DELETE, OPTIONS" }, stop).ConfigureAwait(false);
                return;
            }
            if (!string.Equals(request.Path, EndpointPath, StringComparison.OrdinalIgnoreCase))
            {
                await WriteResponseAsync(stream, 404, "Not Found", TextContentType, "Not found", null, stop).ConfigureAwait(false);
                return;
            }
            if (string.Equals(request.Method, "DELETE", StringComparison.OrdinalIgnoreCase))
            {
                await WriteResponseAsync(stream, 204, "No Content", null, "", null, stop).ConfigureAwait(false);
                return;
            }
            if (!string.Equals(request.Method, "POST", StringComparison.OrdinalIgnoreCase))
            {
                await WriteResponseAsync(stream, 405, "Method Not Allowed", TextContentType, "POST a JSON-RPC message to /mcp",
                    new Dictionary<string, string> { ["Allow"] = "POST, DELETE, OPTIONS" }, stop).ConfigureAwait(false);
                return;
            }
            if (request.Body == null || request.Body.Length == 0)
            {
                await WriteResponseAsync(stream, 400, "Bad Request", JsonContentType, ParseErrorJson(), null, stop).ConfigureAwait(false);
                return;
            }

            JToken token;
            try
            {
                token = JsonRpc.Parse(StrictUtf8.GetString(request.Body));
            }
            catch (Exception ex) when (ex is JsonException || ex is DecoderFallbackException)
            {
                await WriteResponseAsync(stream, 400, "Bad Request", JsonContentType, ParseErrorJson(), null, stop).ConfigureAwait(false);
                return;
            }

            var batch = token as JArray;
            if (batch != null)
            {
                if (batch.Count == 0)
                {
                    await WriteResponseAsync(stream, 400, "Bad Request", JsonContentType, InvalidRequestJson(null), null, stop).ConfigureAwait(false);
                    return;
                }
                var responses = new JArray();
                foreach (var item in batch)
                {
                    var messageObject = item as JObject;
                    var response = messageObject == null
                        ? InvalidRequest(messageObject)
                        : await HandleMessageAsync(messageObject, stop).ConfigureAwait(false);
                    if (response != null)
                        responses.Add(response);
                }
                if (responses.Count == 0)
                {
                    await WriteResponseAsync(stream, 202, "Accepted", null, "", null, stop).ConfigureAwait(false);
                    return;
                }
                await WriteResponseAsync(stream, 200, "OK", JsonContentType, responses.ToString(Formatting.None), null, stop).ConfigureAwait(false);
                return;
            }

            var single = token as JObject;
            if (single == null)
            {
                await WriteResponseAsync(stream, 400, "Bad Request", JsonContentType, InvalidRequestJson(null), null, stop).ConfigureAwait(false);
                return;
            }
            var answer = await HandleMessageAsync(single, stop).ConfigureAwait(false);
            if (answer == null)
            {
                await WriteResponseAsync(stream, 202, "Accepted", null, "", null, stop).ConfigureAwait(false);
                return;
            }
            await WriteResponseAsync(stream, 200, "OK", JsonContentType, answer.ToString(Formatting.None), null, stop).ConfigureAwait(false);
        }

        private async Task<JObject> HandleMessageAsync(JObject message, CancellationToken stop)
        {
            var method = message["method"];
            if (method == null || method.Type != JTokenType.String)
                return InvalidRequest(message["id"]);
            if (!string.Equals((string)method, "tools/call", StringComparison.Ordinal))
                return await _server.HandleAsync(message, stop).ConfigureAwait(false);
            // Host tools are often not thread-safe (the Revit and Pilot APIs live on one thread): the endpoint runs one tool call at a time.
            // The gate covers the whole call, including a pending confirmation card; a queued call waits a bounded time and then gets a busy error.
            Interlocked.Increment(ref _activeToolCalls);
            try
            {
                if (!await _toolCalls.WaitAsync(_toolCallWaitTimeout, stop).ConfigureAwait(false))
                {
                    if (message["id"] == null || message["id"].Type == JTokenType.Null)
                        return null;
                    return JsonRpc.Error(message["id"], ToolCallBusyCode,
                        "The server is busy: another tool call is still running. Try again when it finishes.");
                }
                try
                {
                    return await _server.HandleAsync(message, stop).ConfigureAwait(false);
                }
                finally
                {
                    _toolCalls.Release();
                }
            }
            finally
            {
                Interlocked.Decrement(ref _activeToolCalls);
            }
        }

        private static JObject InvalidRequest(JToken id)
        {
            var error = new JObject { ["code"] = -32600, ["message"] = "Invalid Request" };
            return new JObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id != null ? id.DeepClone() : JValue.CreateNull(),
                ["error"] = error,
            };
        }

        private static string InvalidRequestJson(JToken id) => InvalidRequest(id).ToString(Formatting.None);

        private static string ParseErrorJson() => new JObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = JValue.CreateNull(),
            ["error"] = new JObject { ["code"] = -32700, ["message"] = "Parse error" },
        }.ToString(Formatting.None);

        private static bool IsLoopbackHost(string header, int port)
        {
            if (string.IsNullOrWhiteSpace(header))
                return false;
            var value = header.Trim();
            var name = value;
            var colon = value.LastIndexOf(':');
            if (colon >= 0)
            {
                name = value.Substring(0, colon);
                int parsed;
                if (!int.TryParse(value.Substring(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out parsed) || parsed != port)
                    return false;
            }
            if (name.StartsWith("[", StringComparison.Ordinal) && name.EndsWith("]", StringComparison.Ordinal))
                name = name.Substring(1, name.Length - 2);
            return string.Equals(name, "127.0.0.1", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "localhost", StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, "::1", StringComparison.OrdinalIgnoreCase);
        }

        private static async Task WriteResponseAsync(NetworkStream stream, int status, string reason, string contentType, string body, IDictionary<string, string> headers, CancellationToken stop)
        {
            var bodyBytes = string.IsNullOrEmpty(body) ? new byte[0] : Encoding.UTF8.GetBytes(body);
            var head = new StringBuilder();
            head.Append("HTTP/1.1 ").Append(status.ToString(CultureInfo.InvariantCulture)).Append(' ').Append(reason).Append("\r\n");
            if (!string.IsNullOrEmpty(contentType))
                head.Append("Content-Type: ").Append(contentType).Append("\r\n");
            if (status != 204)
                head.Append("Content-Length: ").Append(bodyBytes.Length.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
            head.Append("Cache-Control: no-store\r\n");
            head.Append("Connection: close\r\n");
            if (headers != null)
            {
                foreach (var pair in headers)
                    head.Append(pair.Key).Append(": ").Append(pair.Value).Append("\r\n");
            }
            head.Append("\r\n");
            var headBytes = Encoding.ASCII.GetBytes(head.ToString());
            await stream.WriteAsync(headBytes, 0, headBytes.Length, stop).ConfigureAwait(false);
            if (bodyBytes.Length > 0)
                await stream.WriteAsync(bodyBytes, 0, bodyBytes.Length, stop).ConfigureAwait(false);
            await stream.FlushAsync(stop).ConfigureAwait(false);
        }
    }
}
