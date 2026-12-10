using System;
using System.Threading;

namespace NetIntelligentChat.Core.Host
{
    public enum WriteMode
    {
        /// <summary>Агент только читает. Инструменты записи не показываются модели и отвечают отказом.</summary>
        ReadOnly,

        /// <summary>Запись разрешена, но каждое изменение подтверждает пользователь карточкой в окне чата.</summary>
        ReadWrite,
    }

    /// <summary>Переключатель режима записи, общий для окна чата и всех инструментов приложения и модулей.</summary>
    public sealed class WriteModeSwitch
    {
        /// <summary>Ответ инструмента записи в режиме «Только чтение»: модель получает его как ошибку и не повторяет попытку.</summary>
        public const string ReadOnlyRefusal =
            "Запись выключена: чат работает в режиме «Только чтение». Не пытайся изменить данные. " +
            "Если изменение нужно, попроси пользователя включить запись переключателем в окне чата.";

        private int _mode;

        public WriteModeSwitch(WriteMode initial = WriteMode.ReadOnly)
        {
            _mode = (int)initial;
        }

        public WriteMode Mode => (WriteMode)Volatile.Read(ref _mode);

        public event EventHandler Changed;

        public void Set(WriteMode mode)
        {
            if (Interlocked.Exchange(ref _mode, (int)mode) != (int)mode)
                Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
