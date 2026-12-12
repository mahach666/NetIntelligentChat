using System;
using System.Collections.Generic;
using System.Linq;

namespace NetIntelligentChat.Core.Extensibility
{
    /// <summary>
    /// The registry of tool sources that the chat reads when it creates a conversation and when it opens the settings. The shared registry (<see cref="Default"/>)
    /// sees not only its own sources but also those published by the application's modules through <see cref="ChatToolSources"/>: whoever loads first,
    /// the registration is not lost (see <see cref="SharedToolSources"/>). Registries created with the constructor see only what was added to them
    /// (for tests and hosts with special rules).
    /// </summary>
    public sealed class ChatToolSourceRegistry
    {
        private readonly object _gate = new object();
        private readonly List<IChatToolSource> _sources = new List<IChatToolSource>();
        private readonly bool _includeShared;

        /// <param name="includeShared">Also see the sources published by the application's modules (<see cref="SharedToolSources"/>).</param>
        public ChatToolSourceRegistry(bool includeShared = false)
        {
            _includeShared = includeShared;
        }

        /// <summary>The process-wide registry: the chat reads it, and the application's modules publish sources through <see cref="ChatToolSources"/>.</summary>
        public static ChatToolSourceRegistry Default { get; } = new ChatToolSourceRegistry(includeShared: true);

        /// <summary>The set of sources changed (registration, replacement, removal). Called from the registering thread.</summary>
        public event EventHandler Changed;

        /// <summary>Whether a source identifier (<see cref="IChatToolSource.Id"/>) is valid.</summary>
        public static bool IsValidId(string id) => SharedToolSources.IsValidId(id);

        /// <summary>The current sources: first those added to this registry (in registration order), then those published by modules (by identifier).</summary>
        public IReadOnlyList<IChatToolSource> Sources
        {
            get
            {
                List<IChatToolSource> own;
                lock (_gate)
                    own = _sources.ToList();
                if (!_includeShared)
                    return own;
                var ids = new HashSet<string>(own.Select(s => s.Id), StringComparer.Ordinal);
                own.AddRange(SharedToolSources.Discover().Where(s => ids.Add(s.Id)));
                return own;
            }
        }

        /// <summary>
        /// Registers a source. A source with the same identifier is replaced (the module was reloaded). The registry does not switch the source on itself:
        /// the user switches it on in the chat settings.
        /// </summary>
        /// <exception cref="ArgumentException">An empty source, an invalid identifier or no title.</exception>
        public void Register(IChatToolSource source)
        {
            if (source == null)
                throw new ArgumentNullException(nameof(source));
            var id = source.Id;
            if (!IsValidId(id))
                throw new ArgumentException("The source identifier “" + id + "” is invalid: lowercase Latin letters, digits and \"-\", starting with a letter, 2–20 characters.", nameof(source));
            if (string.IsNullOrWhiteSpace(source.Title))
                throw new ArgumentException("The source “" + id + "” has no title (Title).", nameof(source));

            lock (_gate)
            {
                var index = _sources.FindIndex(s => s.Id == id);
                if (index >= 0)
                    _sources[index] = source;
                else
                    _sources.Add(source);
            }
            Changed?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>Removes a source (the module is unloaded). false: there was no such source.</summary>
        public bool Unregister(string id)
        {
            bool removed;
            lock (_gate)
                removed = _sources.RemoveAll(s => s.Id == id) > 0;
            if (removed)
                Changed?.Invoke(this, EventArgs.Empty);
            return removed;
        }
    }
}
