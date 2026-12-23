using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Mcp;

namespace NetIntelligentChat.Core.Tools
{
    /// <summary>A tool set that has a preparation step (connecting to external servers) and resources that must be released.</summary>
    public interface IToolSession : IMcpToolProvider, IDisposable
    {
        Task InitializeAsync(CancellationToken cancellation);
    }

    /// <summary>
    /// A provider with text for the system prompt that is known only after it has started: what the connected MCP servers say about
    /// how to use their tools. The agent reads it before every request.
    /// </summary>
    public interface IPromptNoteSource
    {
        /// <summary>The notes, or null when there are none.</summary>
        string PromptNotes();
    }

    /// <summary>A provider that can name a call for the user ("File: read C:\work\a.txt").</summary>
    public interface IToolDescriber
    {
        /// <summary>The label of a call for the chat window, or null if the provider does not know the tool.</summary>
        string Describe(string toolName, JObject arguments);
    }

    /// <summary>
    /// Combines several providers into one set. A tool is found by name; when names collide, the one earlier in the list wins
    /// (the host's tools always come first). Prepares and releases the providers that need it.
    /// </summary>
    public sealed class CompositeToolProvider : IToolSession, IToolCatalog, IToolDescriber, IPromptNoteSource
    {
        private readonly IReadOnlyList<IMcpToolProvider> _providers;
        private readonly IReadOnlyCollection<IMcpToolProvider> _owned;
        private readonly Data.DataSetStore _dataSets;
        private int _disposed;

        /// <param name="providers">Providers in priority order.</param>
        /// <param name="owned">The ones the set owns: they are prepared and released together with it. The host's tools are shared and are not included.</param>
        public CompositeToolProvider(IReadOnlyList<IMcpToolProvider> providers, IReadOnlyCollection<IMcpToolProvider> owned = null, Data.DataSetStore dataSets = null)
        {
            _dataSets = dataSets;
            _providers = providers ?? throw new ArgumentNullException(nameof(providers));
            _owned = owned ?? new IMcpToolProvider[0];
            foreach (var provider in _providers)
                provider.ToolsChanged += OnToolsChanged;
        }

        public event EventHandler ToolsChanged;

        private void OnToolsChanged(object sender, EventArgs args) => ToolsChanged?.Invoke(this, args);

        public IReadOnlyList<McpToolDefinition> ListTools() => Union(p => p.ListTools());

        /// <summary>Also the tools hidden in Read only mode, as far as the providers name them.</summary>
        public IReadOnlyList<McpToolDefinition> AllTools => Union(CatalogOf);

        internal static IReadOnlyList<McpToolDefinition> CatalogOf(IMcpToolProvider provider) => (provider as IToolCatalog)?.AllTools ?? provider.ListTools();

        private IReadOnlyList<McpToolDefinition> Union(Func<IMcpToolProvider, IReadOnlyList<McpToolDefinition>> listOf)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var result = new List<McpToolDefinition>();
            foreach (var provider in _providers)
            {
                foreach (var tool in listOf(provider))
                {
                    if (seen.Add(tool.Name))
                        result.Add(tool);
                }
            }
            return result;
        }

        public async Task<McpToolResult> CallAsync(string name, JObject arguments, CancellationToken cancellation)
        {
            foreach (var provider in _providers)
            {
                if (provider.ListTools().Any(t => t.Name == name))
                {
                    // The host's tools put large selections into the sets of this conversation through DataSetScope.
                    using (_dataSets != null ? Data.DataSetScope.Enter(_dataSets) : null)
                        return await provider.CallAsync(name, arguments, cancellation).ConfigureAwait(false);
                }
            }
            // In Read only mode the write tools are removed from the list, so a call to such a tool looks like a call to an unknown one.
            return McpToolResult.Error("Unknown tool: " + name + ". If it is a write tool, it is hidden in Read only mode: tell the user that writing is turned on in the Mode list under the input box.");
        }

        public string Describe(string toolName, JObject arguments)
        {
            foreach (var provider in _providers)
            {
                if (provider is IToolDescriber describer && provider.ListTools().Any(t => t.Name == toolName))
                    return describer.Describe(toolName, arguments);
            }
            return null;
        }

        public string PromptNotes()
        {
            var notes = _providers.Concat(_owned).Distinct().OfType<IPromptNoteSource>()
                .Select(p => p.PromptNotes()).Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
            return notes.Count == 0 ? null : string.Join("\n", notes);
        }

        public async Task InitializeAsync(CancellationToken cancellation)
        {
            foreach (var provider in _owned.OfType<IToolSession>())
                await provider.InitializeAsync(cancellation).ConfigureAwait(false);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;
            foreach (var provider in _providers)
                provider.ToolsChanged -= OnToolsChanged;
            foreach (var provider in _owned.OfType<IDisposable>())
            {
                try
                {
                    provider.Dispose();
                }
                catch (Exception)
                {
                    // Releasing must not get in the way of closing the chat.
                }
            }
        }
    }
}
