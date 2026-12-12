using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Rpc;

namespace NetIntelligentChat.Core.Mcp
{
    /// <summary>
    /// Secrets of chat sessions. A secret is issued when an ACP session is created and passed to the bridge through an environment variable,
    /// the bridge presents it in the first line of the channel. After the session ends the secret is revoked.
    /// </summary>
    public sealed class SessionSecrets
    {
        private readonly object _gate = new object();
        private readonly List<byte[]> _issued = new List<byte[]>();

        /// <summary>A new random secret in hexadecimal notation (32 bytes).</summary>
        public string Issue()
        {
            var bytes = new byte[32];
            using (var rng = RandomNumberGenerator.Create())
                rng.GetBytes(bytes);
            lock (_gate)
                _issued.Add(bytes);
            return ToHex(bytes);
        }

        public bool Validate(string presented)
        {
            if (!TryParseHex(presented, out var bytes))
                return false;
            var ok = false;
            lock (_gate)
            {
                // All issued secrets are checked without an early exit: the check time does not depend on which one matched.
                foreach (var issued in _issued)
                    ok |= FixedTimeEquals(issued, bytes);
            }
            return ok;
        }

        public void Revoke(string secret)
        {
            if (!TryParseHex(secret, out var bytes))
                return;
            lock (_gate)
                _issued.RemoveAll(issued => FixedTimeEquals(issued, bytes));
        }

        public int Count
        {
            get
            {
                lock (_gate)
                    return _issued.Count;
            }
        }

        public static string ToHex(byte[] bytes)
        {
            var sb = new StringBuilder(bytes.Length * 2);
            foreach (var b in bytes)
                sb.Append(b.ToString("x2"));
            return sb.ToString();
        }

        private static bool TryParseHex(string hex, out byte[] bytes)
        {
            bytes = null;
            if (string.IsNullOrEmpty(hex) || hex.Length != 64)
                return false;
            var result = new byte[32];
            for (var i = 0; i < result.Length; i++)
            {
                if (!byte.TryParse(hex.Substring(i * 2, 2), System.Globalization.NumberStyles.AllowHexSpecifier, null, out result[i]))
                    return false;
            }
            bytes = result;
            return true;
        }

        private static bool FixedTimeEquals(byte[] a, byte[] b)
        {
            if (a.Length != b.Length)
                return false;
            var diff = 0;
            for (var i = 0; i < a.Length; i++)
                diff |= a[i] ^ b[i];
            return diff == 0;
        }
    }

    /// <summary>The channel handshake: the bridge sends {"secret":"..."} as the first line, the module answers {"ok":true|false}.</summary>
    public static class PipeHandshake
    {
        private const int MaxHandshakeLength = 512;

        /// <summary>The bridge side: true if the module accepted the secret.</summary>
        public static async Task<bool> ClientAsync(TextReader reader, TextWriter writer, string secret)
        {
            writer.Write(JsonConvert.SerializeObject(new { secret }));
            writer.Write('\n');
            writer.Flush();
            var ack = await reader.ReadLineAsync().ConfigureAwait(false);
            if (ack == null)
                return false;
            try
            {
                return (bool?)JObject.Parse(ack)["ok"] == true;
            }
            catch (JsonException)
            {
                return false;
            }
        }

        /// <summary>The module side: true if a valid secret was presented. The answer to the bridge is sent inside.</summary>
        public static async Task<bool> ServerAsync(TextReader reader, TextWriter writer, SessionSecrets secrets, TimeSpan timeout)
        {
            var readTask = reader.ReadLineAsync();
            var finished = await Task.WhenAny(readTask, Task.Delay(timeout)).ConfigureAwait(false);
            string hello = finished == readTask ? await readTask.ConfigureAwait(false) : null;

            var ok = false;
            if (hello != null && hello.Length <= MaxHandshakeLength)
            {
                try
                {
                    ok = secrets.Validate((string)JObject.Parse(hello)["secret"]);
                }
                catch (JsonException)
                {
                    ok = false;
                }
            }
            writer.Write(new JObject { ["ok"] = ok }.ToString(Formatting.None));
            writer.Write('\n');
            writer.Flush();
            return ok;
        }
    }

    /// <summary>One bridge session on the module side: the handshake, then MCP over JSON lines.</summary>
    public static class McpSession
    {
        /// <param name="log">The log: the kind of event and data.</param>
        public static async Task RunAsync(TextReader reader, TextWriter writer, McpServer server, IMcpToolProvider tools,
            SessionSecrets secrets, Action<string, object> log, CancellationToken stop)
        {
            if (!await PipeHandshake.ServerAsync(reader, writer, secrets, TimeSpan.FromSeconds(5)).ConfigureAwait(false))
            {
                log?.Invoke("session-rejected", null);
                return;
            }
            log?.Invoke("session-open", null);

            using (var cancellation = CancellationTokenSource.CreateLinkedTokenSource(stop))
            using (var peer = new JsonRpcPeer(reader, writer))
            {
                var initialized = 0;
                EventHandler changed = (s, e) =>
                {
                    if (Volatile.Read(ref initialized) == 0)
                        return;
                    try
                    {
                        peer.SendNotification("notifications/tools/list_changed");
                    }
                    catch (PeerClosedException)
                    {
                        // The bridge has already disconnected.
                    }
                };
                peer.OnRequest = async (method, parameters) =>
                {
                    var result = await server.HandleRequestAsync(method, parameters, cancellation.Token).ConfigureAwait(false);
                    if (method == "initialize")
                        Volatile.Write(ref initialized, 1);
                    return result;
                };
                peer.OnNoise = line => log?.Invoke("session-noise", line);
                tools.ToolsChanged += changed;
                try
                {
                    peer.Start();
                    await peer.Completion.ConfigureAwait(false);
                }
                finally
                {
                    tools.ToolsChanged -= changed;
                    cancellation.Cancel();
                    log?.Invoke("session-closed", null);
                }
            }
        }
    }
}
