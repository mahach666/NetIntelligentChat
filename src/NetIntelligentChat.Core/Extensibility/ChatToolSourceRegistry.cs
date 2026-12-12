using System;
using System.Collections.Generic;
using System.Linq;

namespace NetIntelligentChat.Core.Extensibility
{
    /// <summary>
    /// Реестр источников инструментов, который читает чат при создании беседы и при открытии настроек. Общий реестр (<see cref="Default"/>)
    /// кроме своих источников видит и те, что опубликовали модули приложения через <see cref="ChatToolSources"/>: кто бы ни загрузился первым,
    /// регистрация не теряется (см. <see cref="SharedToolSources"/>). Реестры, созданные конструктором, видят только то, что в них добавили
    /// (для тестов и хозяев с особыми правилами).
    /// </summary>
    public sealed class ChatToolSourceRegistry
    {
        private readonly object _gate = new object();
        private readonly List<IChatToolSource> _sources = new List<IChatToolSource>();
        private readonly bool _includeShared;

        /// <param name="includeShared">Видеть и источники, опубликованные модулями приложения (<see cref="SharedToolSources"/>).</param>
        public ChatToolSourceRegistry(bool includeShared = false)
        {
            _includeShared = includeShared;
        }

        /// <summary>Общий реестр процесса: его читает чат, а модули приложения публикуют источники через <see cref="ChatToolSources"/>.</summary>
        public static ChatToolSourceRegistry Default { get; } = new ChatToolSourceRegistry(includeShared: true);

        /// <summary>Набор источников изменился (регистрация, замена, снятие). Вызывается из потока регистрации.</summary>
        public event EventHandler Changed;

        /// <summary>Допустимый ли идентификатор источника (<see cref="IChatToolSource.Id"/>).</summary>
        public static bool IsValidId(string id) => SharedToolSources.IsValidId(id);

        /// <summary>Текущие источники: сначала добавленные в этот реестр (в порядке регистрации), затем опубликованные модулями (по идентификатору).</summary>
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
        /// Регистрирует источник. Источник с тем же идентификатором заменяется (модуль перезагрузили). Включает источник не сам реестр:
        /// пользователь включает его в настройках чата.
        /// </summary>
        /// <exception cref="ArgumentException">Пустой источник, недопустимый идентификатор или нет названия.</exception>
        public void Register(IChatToolSource source)
        {
            if (source == null)
                throw new ArgumentNullException(nameof(source));
            var id = source.Id;
            if (!IsValidId(id))
                throw new ArgumentException("Идентификатор источника «" + id + "» недопустим: латинские строчные буквы, цифры и «-», начинается с буквы, 2–20 знаков.", nameof(source));
            if (string.IsNullOrWhiteSpace(source.Title))
                throw new ArgumentException("У источника «" + id + "» нет названия (Title).", nameof(source));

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

        /// <summary>Снимает источник (модуль выгружается). false: такого источника не было.</summary>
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
