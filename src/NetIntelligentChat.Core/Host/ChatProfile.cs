using System;
using System.Collections.Generic;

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
            Title = title ?? id;
            Hint = hint;
            EnabledByDefault = enabledByDefault;
        }

        public string Id { get; }

        /// <summary>Подпись флажка: коротко, до 80 знаков (длинный текст в флажке не переносится).</summary>
        public string Title { get; }

        /// <summary>Пояснение под флажком: что входит и чем это чревато.</summary>
        public string Hint { get; }

        public bool EnabledByDefault { get; }
    }

    /// <summary>Тексты окна чата, зависящие от приложения. Значения по умолчанию подходят любому хозяину.</summary>
    public sealed class ChatBranding
    {
        public string InputPlaceholder { get; set; } = "Спросите агента…";

        /// <summary>Чью тему повторяет режим «авто» («Как в Windows», «Как в Pilot»). Хозяин, который сообщает свою тему (ChatHostBuilder.HostTheme), задаёт здесь своё имя.</summary>
        public string ThemeFollowName { get; set; } = "Windows";

        public string WelcomeTitle { get; set; } = "Чем помочь?";

        public string WelcomeSubtitle { get; set; } = "Агент работает от вашего имени и видит только то, что доступно вам.";

        /// <summary>Название контекста в значке и приветствии: «База» у Pilot, «Модель» у Revit.</summary>
        public string ContextLabel { get; set; } = "Контекст";

        /// <summary>Текст значка, пока имя контекста неизвестно («база Pilot»).</summary>
        public string ContextFallback { get; set; } = "контекст";

        /// <summary>Первое слово кнопки доступа под полем ввода: что агент видит всегда («Pilot» → «Pilot · файлы · сеть»).</summary>
        public string AccessHostName { get; set; } = "Приложение";

        /// <summary>Первая строка подсказки к кнопке доступа.</summary>
        public string AccessHostLine { get; set; } = "Агент видит данные приложения от имени вошедшего пользователя.";

        /// <summary>Уведомление при включении записи.</summary>
        public string WriteOnNotice { get; set; } = "Запись включена: агент сможет менять данные. Каждое изменение подтверждается карточкой.";

        /// <summary>Уведомление при выключении записи.</summary>
        public string WriteOffNotice { get; set; } = "Режим «Только чтение»: инструменты записи недоступны агенту.";

        /// <summary>Фраза о записи под приветствием.</summary>
        public string WriteConfirmationNote { get; set; } = "Любая запись выполняется только после вашего подтверждения.";

        /// <summary>Подпись поля «где чат разрешён» в общих настройках.</summary>
        public string AllowedContextLabel { get; set; } = "Где чат разрешён (имена через запятую; пусто: везде)";

        /// <summary>Строка встроенного агента в списке движков.</summary>
        public string BuiltInEngineLabel { get; set; } = "Встроенный агент (внутри приложения, без внешних программ)";

        /// <summary>Сообщение, когда контекст не входит в список разрешённых. {0}: имя контекста, {1}: список разрешённых.</summary>
        public string ContextDisabledFormat { get; set; } = "Чат отключён для «{0}». Разрешены: {1}.";

        /// <summary>Четыре карточки-подсказки на приветствии. Пустой список: карточек нет.</summary>
        public IReadOnlyList<ChatSuggestion> Suggestions { get; set; } = new ChatSuggestion[0];
    }

    /// <summary>Карточка-подсказка на приветствии: заголовок, пояснение и текст запроса.</summary>
    public sealed class ChatSuggestion
    {
        public ChatSuggestion(string title, string subtitle, string prompt, bool sendNow)
        {
            Title = title ?? throw new ArgumentNullException(nameof(title));
            Subtitle = subtitle;
            Prompt = prompt ?? title;
            SendNow = sendNow;
        }

        public string Title { get; }
        public string Subtitle { get; }

        /// <summary>Текст, который попадает в поле ввода.</summary>
        public string Prompt { get; }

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
