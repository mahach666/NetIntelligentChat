using System;
using System.Collections.Generic;
using NetIntelligentChat.Core.Localization;

namespace NetIntelligentChat.Core.Host
{
    /// <summary>
    /// Описание приложения, в которое встроен чат: имя, папка данных, тексты окна и промпт. Всё, что отличает один проект от другого
    /// и не относится к инструментам, задаётся здесь; общий код чата ничего не знает о Pilot, Revit и других хозяевах.
    /// </summary>
    public sealed class ChatProfile
    {
        /// <summary>Имя папки данных в %LocalAppData% (настройки, история, журналы). У каждого хозяина своя.</summary>
        public string ProductId { get; set; } = "NetIntelligentChat";

        /// <summary>Название приложения для текстов («в Pilot», «в Revit»).</summary>
        public string AppName { get; set; } = "приложении";

        /// <summary>Заголовок вкладки или окна чата.</summary>
        public string Title { get; set; } = "Чат с ИИ";

        public string Version { get; set; } = "0.1.0";

        /// <summary>Имя набора инструментов приложения для внешних движков и MCP («pilot»): инструменты видны как pilot_search_objects.</summary>
        public string ToolServerName { get; set; } = "app";

        /// <summary>Префикс идентификаторов UI Automation: по ним автотесты находят элементы окна («PilotChat» даёт PilotChatSend).</summary>
        public string AutomationPrefix { get; set; } = "NetChat";

        /// <summary>Начало имён переменных окружения хозяина, которые нельзя отдавать внешнему движку (логины, секреты), например «PILOT_».</summary>
        public IReadOnlyList<string> SecretEnvironmentPrefixes { get; set; } = new string[0];

        /// <summary>Часть системного промпта о самом приложении и его инструментах. Пусто: короткое общее вступление.</summary>
        public string SystemPrompt { get; set; }

        /// <summary>Тексты окна: приветствие, подсказки, пояснения о данных приложения.</summary>
        public ChatBranding Branding { get; set; } = new ChatBranding();

        /// <summary>Показывать переключатель «Чтение / Запись». Выключается у хозяина без инструментов записи.</summary>
        public bool ShowWriteToggle { get; set; } = true;

        /// <summary>
        /// Предлагать пользователю режим «Без подтверждений» (запись без карточек). Даже при true пункт появляется только после флажка в настройках
        /// («Разрешить режим без подтверждений»); хозяин, чьи данные нельзя менять без вопроса, оставляет false.
        /// </summary>
        public bool OfferUnattendedWrites { get; set; }

        /// <summary>Показывать значок темы в шапке. Хозяин с собственной темой отключает.</summary>
        public bool ShowThemeToggle { get; set; } = true;

        /// <summary>
        /// Группы инструментов приложения, которые пользователь включает и выключает флажками в настройках (вкладка «Доступ»).
        /// Хозяин сам решает, какие из своих инструментов в какую группу входят: фабрика инструментов спрашивает
        /// <see cref="ChatSettings.IsToolGroupEnabled"/> по идентификатору группы.
        /// </summary>
        public IReadOnlyList<ChatToolGroup> ToolGroups { get; set; } = new ChatToolGroup[0];
    }

    /// <summary>Группа инструментов приложения с флажком в настройках.</summary>
    public sealed class ChatToolGroup
    {
        public ChatToolGroup(string id, string title, string hint = null, bool enabledByDefault = true)
        {
            Id = id ?? throw new ArgumentNullException(nameof(id));
            _title = title ?? id;
            _hint = hint;
            EnabledByDefault = enabledByDefault;
        }

        private readonly string _title;
        private readonly string _hint;

        public string Id { get; }

        /// <summary>Подпись флажка: коротко, до 80 знаков (длинный текст в флажке не переносится). Переводится на язык интерфейса при чтении (хозяин пишет по-русски и регистрирует перевод через <c>Loc.Register</c>).</summary>
        public string Title => Loc.T(_title);

        /// <summary>Пояснение под флажком: что входит и чем это чревато. Переводится при чтении.</summary>
        public string Hint => _hint == null ? null : Loc.T(_hint);

        public bool EnabledByDefault { get; }
    }

    /// <summary>Тексты окна чата, зависящие от приложения. Значения по умолчанию подходят любому хозяину.</summary>
    public sealed class ChatBranding
    {
        public string InputPlaceholder { get => Loc.T(_inputPlaceholder); set => _inputPlaceholder = value; }
        private string _inputPlaceholder = Loc.K("Ask the agent…");

        /// <summary>Чью тему повторяет режим «авто» («Как в Windows», «Как в Pilot»). Хозяин, который сообщает свою тему (ChatHostBuilder.HostTheme), задаёт здесь своё имя.</summary>
        public string ThemeFollowName { get; set; } = "Windows";

        /// <summary>Чей язык повторяет режим «Как в …» в настройках языка («Windows», «Pilot»). Хозяин, который сообщает свой язык (ChatHostBuilder.HostLanguage), задаёт здесь своё имя.</summary>
        public string LanguageFollowName { get; set; } = "Windows";

        public string WelcomeTitle { get => Loc.T(_welcomeTitle); set => _welcomeTitle = value; }
        private string _welcomeTitle = Loc.K("How can I help?");

        public string WelcomeSubtitle { get => Loc.T(_welcomeSubtitle); set => _welcomeSubtitle = value; }
        private string _welcomeSubtitle = Loc.K("The agent works on your behalf and sees only what is available to you.");

        /// <summary>Название контекста в значке и приветствии: «База» у Pilot, «Модель» у Revit.</summary>
        public string ContextLabel { get => Loc.T(_contextLabel); set => _contextLabel = value; }
        private string _contextLabel = Loc.K("Context");

        /// <summary>Текст значка, пока имя контекста неизвестно («база Pilot»).</summary>
        public string ContextFallback { get => Loc.T(_contextFallback); set => _contextFallback = value; }
        private string _contextFallback = Loc.K("context");

        /// <summary>Первое слово кнопки доступа под полем ввода: что агент видит всегда («Pilot» → «Pilot · файлы · сеть»).</summary>
        public string AccessHostName { get => Loc.T(_accessHostName); set => _accessHostName = value; }
        private string _accessHostName = Loc.K("Application");

        /// <summary>Первая строка подсказки к кнопке доступа.</summary>
        public string AccessHostLine { get => Loc.T(_accessHostLine); set => _accessHostLine = value; }
        private string _accessHostLine = Loc.K("The agent sees the application data on behalf of the signed-in user.");

        /// <summary>Уведомление при включении записи.</summary>
        public string WriteOnNotice { get => Loc.T(_writeOnNotice); set => _writeOnNotice = value; }
        private string _writeOnNotice = Loc.K("Writing is on: the agent can change data. Every change is confirmed with a card.");

        /// <summary>Уведомление при выключении записи.</summary>
        public string WriteOffNotice { get => Loc.T(_writeOffNotice); set => _writeOffNotice = value; }
        private string _writeOffNotice = Loc.K("“Read only” mode: the agent has no write tools.");

        /// <summary>Фраза о записи под приветствием.</summary>
        public string WriteConfirmationNote { get => Loc.T(_writeConfirmationNote); set => _writeConfirmationNote = value; }
        private string _writeConfirmationNote = Loc.K("Any write happens only after your confirmation.");

        /// <summary>Подпись поля «где чат разрешён» в общих настройках.</summary>
        public string AllowedContextLabel { get => Loc.T(_allowedContextLabel); set => _allowedContextLabel = value; }
        private string _allowedContextLabel = Loc.K("Where the chat is allowed (names separated by commas; empty: everywhere)");

        /// <summary>Строка встроенного агента в списке движков.</summary>
        public string BuiltInEngineLabel { get => Loc.T(_builtInEngineLabel); set => _builtInEngineLabel = value; }
        private string _builtInEngineLabel = Loc.K("Built-in agent (inside the application, no external programs)");

        /// <summary>Сообщение, когда контекст не входит в список разрешённых. {0}: имя контекста, {1}: список разрешённых.</summary>
        public string ContextDisabledFormat { get => Loc.T(_contextDisabledFormat); set => _contextDisabledFormat = value; }
        private string _contextDisabledFormat = Loc.K("The chat is disabled for “{0}”. Allowed: {1}.");

        /// <summary>Четыре карточки-подсказки на приветствии. Пустой список: карточек нет.</summary>
        public IReadOnlyList<ChatSuggestion> Suggestions { get; set; } = new ChatSuggestion[0];
    }

    /// <summary>Карточка-подсказка на приветствии: заголовок, пояснение и текст запроса.</summary>
    public sealed class ChatSuggestion
    {
        public ChatSuggestion(string title, string subtitle, string prompt, bool sendNow)
        {
            _title = title ?? throw new ArgumentNullException(nameof(title));
            _subtitle = subtitle;
            _prompt = prompt ?? title;
            SendNow = sendNow;
        }

        // Тексты хозяина переводятся при показе: хозяин, который знает английский, добавляет переводы через Loc.Register.
        private readonly string _title;
        private readonly string _subtitle;
        private readonly string _prompt;

        public string Title => Loc.T(_title);
        public string Subtitle => _subtitle == null ? null : Loc.T(_subtitle);

        /// <summary>Текст, который попадает в поле ввода.</summary>
        public string Prompt => Loc.T(_prompt);

        /// <summary>true: запрос сразу отправляется; false: остаётся в поле, чтобы пользователь дописал.</summary>
        public bool SendNow { get; }
    }

    /// <summary>Контекст, в котором сейчас работает хозяин: база Pilot, модель Revit. Показывается в шапке; от него зависит разрешение чата.</summary>
    public sealed class ChatContext
    {
        public static ChatContext None { get; } = new ChatContext(null, null);

        public ChatContext(string name, string details)
        {
            Name = name;
            Details = details;
        }

        public string Name { get; }

        /// <summary>Пояснение для подсказки: сервер, путь к файлу.</summary>
        public string Details { get; }
    }
}
