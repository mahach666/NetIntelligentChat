using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace NetIntelligentChat.Core.Extensibility
{
    /// <summary>
    /// Реестр источников инструментов. Модули приложения регистрируются здесь при запуске; чат читает реестр при создании беседы
    /// и при открытии настроек. Реестр не зависит от порядка загрузки модулей: кто бы ни загрузился первым, регистрация не теряется.
    /// </summary>
    public sealed class ChatToolSourceRegistry
    {
        private static readonly Regex IdPattern = new Regex("^[a-z][a-z0-9-]{1,19}$", RegexOptions.Compiled);

        private readonly object _gate = new object();
        private readonly List<IChatToolSource> _sources = new List<IChatToolSource>();

        /// <summary>Общий реестр процесса. Его читает чат, в него регистрируются модули.</summary>
        public static ChatToolSourceRegistry Default { get; } = new ChatToolSourceRegistry();

        /// <summary>Набор источников изменился (регистрация, замена, снятие). Вызывается из потока регистрации.</summary>
        public event EventHandler Changed;

        /// <summary>Допустимый ли идентификатор источника (<see cref="IChatToolSource.Id"/>).</summary>
        public static bool IsValidId(string id) => id != null && IdPattern.IsMatch(id);

        /// <summary>Текущие источники в порядке регистрации.</summary>
        public IReadOnlyList<IChatToolSource> Sources
        {
            get
            {
                lock (_gate)
                    return _sources.ToList();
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

    /// <summary>Короткий путь для модулей: <c>ChatToolSources.Register(new MyTools());</c> в общий реестр процесса.</summary>
    public static class ChatToolSources
    {
        /// <inheritdoc cref="ChatToolSourceRegistry.Register"/>
        public static void Register(IChatToolSource source) => ChatToolSourceRegistry.Default.Register(source);

        /// <inheritdoc cref="ChatToolSourceRegistry.Unregister"/>
        public static bool Unregister(string id) => ChatToolSourceRegistry.Default.Unregister(id);
    }
}
