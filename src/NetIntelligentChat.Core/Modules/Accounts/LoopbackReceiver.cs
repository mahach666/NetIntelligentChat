using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NetIntelligentChat.Core.Localization;

namespace NetIntelligentChat.Core.Accounts
{
    /// <summary>
    /// A one-shot web server on the loopback interface that receives the browser's redirect at the end of an OAuth sign-in.
    /// It listens only on 127.0.0.1 (and ::1 when available), on a free port, and answers a single request to the callback path.
    /// </summary>
    public sealed class LoopbackReceiver : IDisposable
    {
        private const int MaxRequestBytes = 16 * 1024;

        private readonly List<TcpListener> _listeners = new List<TcpListener>();
        private readonly string _path;
        private readonly string _pageTitle;

        /// <param name="path">Callback path, for example <c>/callback</c>.</param>
        /// <param name="pageTitle">Application name shown on the page the browser ends up on.</param>
        public LoopbackReceiver(string path = "/callback", string pageTitle = null)
        {
            _path = path.StartsWith("/", StringComparison.Ordinal) ? path : "/" + path;
            _pageTitle = pageTitle ?? "NetIntelligentChat";

            var v4 = new TcpListener(IPAddress.Loopback, 0);
            v4.Start();
            _listeners.Add(v4);
            Port = ((IPEndPoint)v4.LocalEndpoint).Port;

            if (Socket.OSSupportsIPv6)
            {
                try
                {
                    var v6 = new TcpListener(IPAddress.IPv6Loopback, Port);
                    v6.Start();
                    _listeners.Add(v6);
                }
                catch (SocketException)
                {
                    // The browser falls back to 127.0.0.1 when ::1 refuses the connection.
                }
            }
        }

        public int Port { get; }

        /// <summary>The address to give the provider as the redirect target. "localhost" is what providers accept for desktop apps.</summary>
        public string RedirectUri => "http://localhost:" + Port + _path;

        /// <summary>
        /// Waits for the browser to arrive at the callback path and returns its query parameters.
        /// Requests to other paths (favicon, probes) get 404 and do not end the wait.
        /// </summary>
        public async Task<IDictionary<string, string>> WaitAsync(CancellationToken cancellation)
        {
            var result = new TaskCompletionSource<IDictionary<string, string>>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (cancellation.Register(() => result.TrySetCanceled(cancellation)))
            {
                foreach (var listener in _listeners)
                    _ = AcceptLoopAsync(listener, result, cancellation);
                return await result.Task.ConfigureAwait(false);
            }
        }

        private async Task AcceptLoopAsync(TcpListener listener, TaskCompletionSource<IDictionary<string, string>> result, CancellationToken cancellation)
        {
            while (!result.Task.IsCompleted && !cancellation.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is ObjectDisposedException || ex is SocketException || ex is InvalidOperationException)
                {
                    return;
                }

                // Browsers open idle speculative connections: every connection is served on its own so one of them cannot block the real request.
                _ = ServeAsync(client, result, cancellation);
            }
        }

        private async Task ServeAsync(TcpClient client, TaskCompletionSource<IDictionary<string, string>> result, CancellationToken cancellation)
        {
            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            {
                limit.CancelAfter(TimeSpan.FromSeconds(10));
                var query = await HandleAsync(client, limit.Token).ConfigureAwait(false);
                if (query != null)
                    result.TrySetResult(query);
            }
        }

        /// <summary>Reads one request; answers the callback with the result page and returns its query, anything else gets 404 and null.</summary>
        private async Task<IDictionary<string, string>> HandleAsync(TcpClient client, CancellationToken cancellation)
        {
            using (client)
            {
                try
                {
                    client.ReceiveTimeout = 5000;
                    client.SendTimeout = 5000;
                    var stream = client.GetStream();
                    var head = await ReadHeadAsync(stream, cancellation).ConfigureAwait(false);
                    var line = (head ?? "").Split('\n').FirstOrDefault() ?? "";
                    var parts = line.Trim().Split(' ');
                    if (parts.Length < 2 || parts[0] != "GET")
                    {
                        await WriteAsync(stream, 405, "Method Not Allowed", "").ConfigureAwait(false);
                        return null;
                    }

                    var target = parts[1];
                    var question = target.IndexOf('?');
                    var path = question < 0 ? target : target.Substring(0, question);
                    if (!string.Equals(path, _path, StringComparison.Ordinal))
                    {
                        await WriteAsync(stream, 404, "Not Found", "").ConfigureAwait(false);
                        return null;
                    }

                    var query = ParseQuery(question < 0 ? "" : target.Substring(question + 1));
                    var failed = query.ContainsKey("error") || !query.ContainsKey("code");
                    await WriteAsync(stream, 200, "OK", ResultPage(!failed)).ConfigureAwait(false);
                    return query;
                }
                catch (Exception ex) when (ex is IOException || ex is SocketException || ex is ObjectDisposedException || ex is OperationCanceledException)
                {
                    return null;
                }
            }
        }

        private static async Task<string> ReadHeadAsync(NetworkStream stream, CancellationToken cancellation)
        {
            var buffer = new byte[2048];
            var text = new StringBuilder();
            while (text.Length < MaxRequestBytes)
            {
                var read = await stream.ReadAsync(buffer, 0, buffer.Length, cancellation).ConfigureAwait(false);
                if (read == 0)
                    break;
                text.Append(Encoding.ASCII.GetString(buffer, 0, read));
                if (text.ToString().Contains("\r\n\r\n") || text.ToString().Contains("\n\n"))
                    break;
            }
            return text.ToString();
        }

        internal static Dictionary<string, string> ParseQuery(string query)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var pair in (query ?? "").Split(new[] { '&' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var equals = pair.IndexOf('=');
                var key = Uri.UnescapeDataString((equals < 0 ? pair : pair.Substring(0, equals)).Replace('+', ' '));
                var value = equals < 0 ? "" : Uri.UnescapeDataString(pair.Substring(equals + 1).Replace('+', ' '));
                if (!result.ContainsKey(key))
                    result[key] = value;
            }
            return result;
        }

        private string ResultPage(bool success)
        {
            var title = System.Net.WebUtility.HtmlEncode(_pageTitle);
            var message = success
                ? Loc.T("Signed in. You can close this tab and go back to the application.")
                : Loc.T("Sign-in was not completed. You can close this tab and try again in the application.");
            return "<!doctype html><html><head><meta charset=\"utf-8\"><title>" + title + "</title>"
                + "<style>body{font:16px system-ui,sans-serif;margin:15vh auto;max-width:28em;padding:0 1em;color:#222}h1{font-size:1.3em}</style></head>"
                + "<body><h1>" + title + "</h1><p>" + System.Net.WebUtility.HtmlEncode(message) + "</p></body></html>";
        }

        private static async Task WriteAsync(NetworkStream stream, int code, string reason, string body)
        {
            var payload = Encoding.UTF8.GetBytes(body);
            var head = "HTTP/1.1 " + code + " " + reason + "\r\n"
                + "Content-Type: text/html; charset=utf-8\r\n"
                + "Content-Length: " + payload.Length + "\r\n"
                + "Cache-Control: no-store\r\n"
                + "Content-Security-Policy: default-src 'none'; style-src 'unsafe-inline'\r\n"
                + "X-Content-Type-Options: nosniff\r\n"
                + "Connection: close\r\n\r\n";
            var bytes = Encoding.ASCII.GetBytes(head);
            await stream.WriteAsync(bytes, 0, bytes.Length).ConfigureAwait(false);
            await stream.WriteAsync(payload, 0, payload.Length).ConfigureAwait(false);
            await stream.FlushAsync().ConfigureAwait(false);
        }

        public void Dispose()
        {
            foreach (var listener in _listeners)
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
    }
}
