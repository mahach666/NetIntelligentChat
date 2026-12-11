using System;
using System.Threading;
using System.Threading.Tasks;

namespace NetIntelligentChat.Core.Host
{
    public enum WriteMode
    {
        /// <summary>Агент только читает. Инструменты записи не показываются модели и отвечают отказом.</summary>
        ReadOnly,

        /// <summary>Запись разрешена, но каждое изменение подтверждает пользователь карточкой в окне чата.</summary>
        ReadWrite,
    }

    /// <summary>
    /// Уровень доступа агента к записи, как его видит пользователь: список «Режим» под полем ввода. Первые два — это <see cref="WriteMode"/>,
    /// третий — запись без карточек, и он только по явному разрешению пользователя в настройках.
    /// </summary>
    public enum AccessLevel
    {
        /// <summary>Агент только читает.</summary>
        ReadOnly,

        /// <summary>Агент предлагает изменения, каждое подтверждается карточкой.</summary>
        Ask,

        /// <summary>Агент меняет данные сразу, без карточек. Не сохраняется между запусками.</summary>
        Auto,
    }

    /// <summary>Переключатель режима записи, общий для окна чата и всех инструментов приложения и модулей.</summary>
    public sealed class WriteModeSwitch
    {
        /// <summary>Ответ инструмента записи в режиме «Только чтение»: модель получает его как ошибку и не повторяет попытку.</summary>
        public const string ReadOnlyRefusal =
            "Запись выключена: чат работает в режиме «Только чтение». Не пытайся изменить данные. " +
            "Если изменение нужно, попроси пользователя включить запись в списке «Режим» под полем ввода.";

        private readonly object _gate = new object();
        private int _mode;
        private int _auto;

        public WriteModeSwitch(WriteMode initial = WriteMode.ReadOnly)
        {
            _mode = (int)initial;
        }

        public WriteMode Mode => (WriteMode)Volatile.Read(ref _mode);

        /// <summary>Запись разрешена и карточки подтверждения не показываются (<see cref="AccessLevel.Auto"/>). Только вместе с <see cref="WriteMode.ReadWrite"/>.</summary>
        public bool AutoApprove => Mode == WriteMode.ReadWrite && Volatile.Read(ref _auto) == 1;

        public AccessLevel Level => Mode == WriteMode.ReadOnly ? AccessLevel.ReadOnly : AutoApprove ? AccessLevel.Auto : AccessLevel.Ask;

        public event EventHandler Changed;

        /// <summary>Выбирает «Только чтение» или «С подтверждением»; запись без карточек этим вызовом выключается.</summary>
        public void Set(WriteMode mode) => Set(mode == WriteMode.ReadOnly ? AccessLevel.ReadOnly : AccessLevel.Ask);

        public void Set(AccessLevel level)
        {
            bool changed;
            lock (_gate)
            {
                var mode = level == AccessLevel.ReadOnly ? WriteMode.ReadOnly : WriteMode.ReadWrite;
                var auto = level == AccessLevel.Auto ? 1 : 0;
                changed = _mode != (int)mode || _auto != auto;
                Volatile.Write(ref _mode, (int)mode);
                Volatile.Write(ref _auto, auto);
            }
            if (changed)
                Changed?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// Подтверждение записи. В режиме без карточек разрешает сразу (и пишет об этом в журнал), иначе спрашивает пользователя.
        /// Только для записи данных: сеть и вызовы расширений подтверждаются по своим настройкам и этим режимом не отменяются.
        /// </summary>
        public Task<ConfirmationDecision> ConfirmWriteAsync(IConfirmationService service, ConfirmationRequest request, TimeSpan timeout,
            CancellationToken cancellation, Action<string, object> log = null, string tool = null)
        {
            if (AutoApprove)
            {
                log?.Invoke("write-auto-approved", new { tool, request?.Title });
                return Task.FromResult(ConfirmationDecision.Approved);
            }
            return service.RequestAsync(request, timeout, cancellation);
        }
    }
}
