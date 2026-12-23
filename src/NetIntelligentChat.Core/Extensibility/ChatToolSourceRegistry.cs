using System;
using System.Collections.Generic;
using System.Linq;

namespace NetIntelligentChat.Core.Extensibility
{
    /// <summary>A source as the chat found it: with the assembly it comes from and, if it cannot be used, the reason.</summary>
    public sealed class ChatToolSourceEntry
    {
        internal ChatToolSourceEntry(string id, string title, string description, string publisher, IChatToolSource source, string failure)
        {
            Id = id;
            Title = string.IsNullOrWhiteSpace(title) ? id : title.Trim();
            Description = description;
            Publisher = publisher;
            Source = source;
            Failure = failure;
        }

        public string Id { get; }

        /// <summary>The title; the identifier if the source did not answer.</summary>
        public string Title { get; }
        public string Description { get; }

        /// <summary>The name of the assembly a module published it from. Null: the host itself added it to the registry, or the assembly is unknown.</summary>
        public string Publisher { get; }

        /// <summary>null: the source cannot be used, see <see cref="Failure"/>.</summary>
        public IChatToolSource Source { get; }
        public string Failure { get; }
    }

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

        /// <summary>Whether there is any source at all. Asks no module, so it is cheap.</summary>
        internal bool Any
        {
            get
            {
                lock (_gate)
                {
                    if (_sources.Count > 0)
                        return true;
                }
                return _includeShared && SharedToolSources.Any;
            }
        }

        /// <summary>
        /// The same sources as in <see cref="Sources"/> with their origin, and those that did not answer. Not for the UI thread: new modules are asked for their
        /// description and may take up to <see cref="SharedToolSources.SetupTimeout"/>.
        /// </summary>
        public IReadOnlyList<ChatToolSourceEntry> Entries
        {
            get
            {
                List<IChatToolSource> own;
                lock (_gate)
                    own = _sources.ToList();
                var entries = own.Select(EntryOf).ToList();
                if (_includeShared)
                {
                    var ids = new HashSet<string>(entries.Select(e => e.Id), StringComparer.Ordinal);
                    entries.AddRange(SharedToolSources.DiscoverAll().Where(p => ids.Add(p.Id))
                        .Select(p => new ChatToolSourceEntry(p.Id, p.Source?.Title, p.Source?.Description, p.Publisher, p.Source, p.Failure)));
                }
                return entries;
            }
        }

        private static ChatToolSourceEntry EntryOf(IChatToolSource source)
        {
            var id = source.Id;
            try
            {
                return new ChatToolSourceEntry(id, source.Title, source.Description, null, source, null);
            }
            catch (Exception ex)
            {
                return new ChatToolSourceEntry(id, null, null, null, null, ex.GetType().Name + ": " + ex.Message); // foreign code: its texts may fail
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
