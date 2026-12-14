using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Localization;
using NetIntelligentChat.Core.Rpc;
using NetIntelligentChat.Core.Settings;

namespace NetIntelligentChat.Core.Extensions
{
    /// <summary>What <see cref="KnowledgeBaseSetup.CheckAsync"/> found out: the text is ready to show to the user.</summary>
    public sealed class ConnectionCheck
    {
        public bool Ok { get; set; }

        /// <summary>One line for the user: what works or what to do.</summary>
        public string Message { get; set; }

        /// <summary>The server's own name from the MCP handshake, if it sent one.</summary>
        public string ServerName { get; set; }

        /// <summary>The names of the tools the server offers (without the prefix the chat adds).</summary>
        public IReadOnlyList<string> Tools { get; set; } = new string[0];
    }

    /// <summary>
    /// Connecting a knowledge base: a server such as EzRag that keeps the user's documents and answers search, read and picture requests over MCP.
    /// It is an ordinary extension server (<see cref="McpServerSetting"/>), so this class only makes the setup short: an address and an access key
    /// become a ready entry, and a check tells at once whether the address and the key work.
    /// </summary>
    public static class KnowledgeBaseSetup
    {
        /// <summary>The name (and tool prefix) a knowledge base gets: its tools become <c>ezrag_search</c>, <c>ezrag_read_file</c>, and so on.</summary>
        public const string DefaultName = "ezrag";

        /// <summary>How long the check waits for the server.</summary>
        public static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(10);

        /// <summary>
        /// Turns what the user typed into the MCP address: a missing scheme is http, a missing path (or the server's own address) becomes <c>/mcp</c>,
        /// an address copied with <c>?key=…</c> gives the key back separately so that it never stays in the address.
        /// </summary>
        public static bool TryNormalizeAddress(string input, out Uri address, out string keyFromAddress, out string problem)
        {
            address = null;
            keyFromAddress = null;
            problem = null;
            var text = (input ?? "").Trim();
            if (text.Length == 0)
            {
                problem = Loc.T("Type the address of the server, for example http://localhost:8765.");
                return false;
            }
            if (text.IndexOf("://", StringComparison.Ordinal) < 0)
                text = "http://" + text;
            if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) || string.IsNullOrEmpty(uri.Host))
            {
                problem = Loc.T("This is not a web address. Use something like http://localhost:8765 or https://rag.company.local.");
                return false;
            }

            foreach (var pair in uri.Query.TrimStart('?').Split(new[] { '&' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var parts = pair.Split(new[] { '=' }, 2);
                if (parts.Length == 2 && string.Equals(parts[0], "key", StringComparison.OrdinalIgnoreCase))
                    keyFromAddress = Uri.UnescapeDataString(parts[1]);
            }

            var path = uri.AbsolutePath.TrimEnd('/');
            if (!path.EndsWith("/mcp", StringComparison.OrdinalIgnoreCase))
                path += "/mcp";
            address = new UriBuilder(uri.Scheme, uri.Host, uri.IsDefaultPort ? -1 : uri.Port, path).Uri;
            return true;
        }

        /// <summary>The ready entry for the settings: Bearer key header (stored encrypted), no question for tools the server marks read only.</summary>
        public static McpServerSetting Create(Uri address, string key, IEnumerable<string> usedNames = null)
        {
            if (address == null)
                throw new ArgumentNullException(nameof(address));
            var used = new HashSet<string>(usedNames ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            var name = DefaultName;
            for (var i = 2; used.Contains(name); i++)
                name = DefaultName + i;

            var server = new McpServerSetting
            {
                Name = name,
                Url = address.AbsoluteUri,
                Confirm = McpConfirm.ReadOnlyAuto,
                KnowledgeBase = true,
            };
            if (!string.IsNullOrWhiteSpace(key))
                server.Headers.Add(new EnvVarSetting { Name = "Authorization", Value = "Bearer " + key.Trim(), Secret = true });
            return server;
        }

        /// <summary>Connects like the chat does (handshake, list of tools) and says in one line what happened. Never throws for a server problem.</summary>
        public static async Task<ConnectionCheck> CheckAsync(HttpClient http, McpServerSetting server, CancellationToken cancellation)
        {
            if (http == null)
                throw new ArgumentNullException(nameof(http));
            if (server == null || string.IsNullOrWhiteSpace(server.Url))
                return new ConnectionCheck { Message = Loc.T("Checking works for servers with an address.") };
            if (!TryNormalizeAddress(server.Url, out var address, out _, out var problem))
                return new ConnectionCheck { Message = problem };

            McpClient client = null;
            try
            {
                client = new McpClient(new HttpMcpTransport(http, address, server.Headers), server.Name);
                using (var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
                {
                    limit.CancelAfter(CheckTimeout);
                    await client.InitializeAsync(limit.Token).ConfigureAwait(false);
                    var tools = (await client.ListToolsAsync(limit.Token).ConfigureAwait(false)).Select(t => t.Name).ToList();
                    var label = string.IsNullOrWhiteSpace(client.ServerName) ? address.Host : client.ServerName;
                    return new ConnectionCheck
                    {
                        Ok = true,
                        ServerName = client.ServerName,
                        Tools = tools,
                        Message = tools.Count == 0
                            ? Loc.F("Connected to “{0}”, but the server offers no tools.", label)
                            : Loc.F("Connected to “{0}”. Tools: {1}.", label, string.Join(", ", tools.Take(8)) + (tools.Count > 8 ? ", …" : "")),
                    };
                }
            }
            catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
            {
                return new ConnectionCheck { Message = Loc.F("The server did not answer within {0} s. Check the address and that the server is running.", (int)CheckTimeout.TotalSeconds) };
            }
            catch (JsonRpcException ex)
            {
                return new ConnectionCheck { Message = Describe(ex, address) };
            }
            catch (HttpRequestException ex)
            {
                return new ConnectionCheck { Message = Loc.F("The server cannot be reached: {0}", Inner(ex)) };
            }
            finally
            {
                client?.Dispose();
            }
        }

        private static string Describe(JsonRpcException ex, Uri address)
        {
            var reason = (string)(ex.Data as JObject)?[HttpMcpTransport.UnreachableField];
            if (reason != null)
                return Loc.F("The server cannot be reached: {0}", reason);
            var status = (int?)(ex.Data as JObject)?[HttpMcpTransport.HttpStatusField];
            switch (status)
            {
                case 401:
                case 403:
                    return Loc.T("The server did not accept the access key. Copy the key again from the Connect tab of the server page.");
                case 404:
                    return Loc.F("Nothing answers at {0}. The MCP address of an EzRag server ends with /mcp.", address.AbsoluteUri);
                default:
                    return Loc.F("The server answered with an error: {0}", ex.Message);
            }
        }

        private static string Inner(Exception ex)
        {
            while (ex.InnerException != null)
                ex = ex.InnerException;
            return ex.Message;
        }
    }
}
