using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Threading;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Settings;
using NetIntelligentChat.Core.Tools;

namespace NetIntelligentChat.Wpf.Hosting
{
    /// <summary>Что чат даёт фабрике инструментов приложения: подтверждения, режим записи, журнал, UI-поток, папки данных.</summary>
    internal sealed class ChatHostServices
    {
        public IConfirmationService Confirmations { get; set; }
        public WriteModeSwitch Mode { get; set; }
        public Action<string, object> Log { get; set; }
        public Dispatcher Ui { get; set; }
        public ChatPaths Paths { get; set; }
        public ChatProfile Profile { get; set; }

        /// <summary>Включена ли у пользователя группа инструментов (<see cref="ChatProfile.ToolGroups"/>). Читает настройки при каждом вызове.</summary>
        public Func<string, bool> IsToolGroupEnabled { get; set; }

        /// <summary>
        /// Папки, которые пользователь разрешил агенту в настройках («Доступ → Файлы»), в виде правил проверки путей. Читает настройки при каждом вызове;
        /// null, если доступ к файлам выключен или папок нет. Инструменты хозяина, которые читают или пишут файлы на компьютере, обязаны проверять пути через неё.
        /// </summary>
        public Func<FolderPolicy> FilePolicy { get; set; }
    }

    /// <summary>
    /// Собирает чат для приложения-хозяина из частей: профиль (тексты, имя, промпт), инструменты приложения, модули, место показа.
    /// Модули подключаются явно: что не добавлено, того в чате нет (ни настроек, ни инструментов).
    /// <code>
    /// var host = new ChatHostBuilder(profile, dispatcher)
    ///     .Context(new ChatContext("база", "сервер"))
    ///     .Surface(surface)
    ///     .Tools(services => new MyTools(services.Confirmations, services.Mode))
    ///     .Module(new FilesModule()).Module(new WebModule())
    ///     .Build();
    /// </code>
    /// </summary>
    internal sealed class ChatHostBuilder
    {
        internal ChatProfile Profile { get; }
        internal Dispatcher Ui { get; }
        internal ChatContext ContextValue { get; private set; } = ChatContext.None;
        internal IChatSurface SurfaceValue { get; private set; }
        internal Func<ChatHostServices, IMcpToolProvider> ToolsFactory { get; private set; }
        internal List<IChatModule> Modules { get; } = new List<IChatModule>();
        internal string LocalAppDataValue { get; private set; } = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        internal ISecretProtector ProtectorValue { get; private set; }
        internal Func<ChatSettings> DefaultsValue { get; private set; }
        internal Func<bool?> HostThemeValue { get; private set; }
        internal Func<string> HostLanguageValue { get; private set; }

        public ChatHostBuilder(ChatProfile profile, Dispatcher ui)
        {
            Profile = profile ?? throw new ArgumentNullException(nameof(profile));
            Ui = ui ?? throw new ArgumentNullException(nameof(ui));
        }

        /// <summary>Текущий контекст приложения (база, модель): показывается в шапке, по нему проверяется список разрешённых.</summary>
        public ChatHostBuilder Context(ChatContext context)
        {
            ContextValue = context ?? ChatContext.None;
            return this;
        }

        public ChatHostBuilder Surface(IChatSurface surface)
        {
            SurfaceValue = surface;
            return this;
        }

        /// <summary>Инструменты приложения. Они всегда идут первыми в наборе агента.</summary>
        public ChatHostBuilder Tools(Func<ChatHostServices, IMcpToolProvider> factory)
        {
            ToolsFactory = factory;
            return this;
        }

        public ChatHostBuilder Module(IChatModule module)
        {
            if (module == null)
                throw new ArgumentNullException(nameof(module));
            if (Modules.Any(m => m.Id == module.Id))
                throw new InvalidOperationException("Модуль «" + module.Id + "» уже подключён.");
            Modules.Add(module);
            return this;
        }

        /// <summary>Подключает все встроенные модули инструментов: файлы, сеть, расширения MCP, правила и команды, наборы результатов, подключённые модули приложения.</summary>
        public ChatHostBuilder StandardModules()
        {
            Module(new Core.Modules.UserContentModule());
            Module(new Core.Modules.FilesModule());
            Module(new Core.Modules.DataSetsModule());
            Module(new Core.Modules.WebModule());
            Module(new Core.Modules.AccountsModule());
            Module(new Core.Modules.ToolSourcesModule());
            return Module(new Core.Modules.McpExtensionsModule());
        }

        /// <summary>Каталог, внутри которого создаётся папка данных (по умолчанию %LocalAppData%). Нужен снимкам интерфейса и тестам.</summary>
        public ChatHostBuilder DataRoot(string localAppData)
        {
            LocalAppDataValue = localAppData;
            return this;
        }

        /// <summary>Защита секретов в настройках и истории. По умолчанию DPAPI текущего пользователя Windows.</summary>
        public ChatHostBuilder Protector(ISecretProtector protector)
        {
            ProtectorValue = protector;
            return this;
        }

        /// <summary>Настройки первого запуска: свои провайдеры, тема, режим записи по умолчанию. Применяются, пока у пользователя нет файла настроек.</summary>
        public ChatHostBuilder Defaults(Func<ChatSettings> defaults)
        {
            DefaultsValue = defaults;
            return this;
        }

        /// <summary>
        /// Тема приложения для режима «авто» (true тёмная, false светлая, null неизвестна): чат повторяет тему хозяина, а не Windows.
        /// Вызывается в UI-потоке при показе окон; исключения и null приводят к теме Windows.
        /// </summary>
        public ChatHostBuilder HostTheme(Func<bool?> prefersDark)
        {
            HostThemeValue = prefersDark;
            return this;
        }

        /// <summary>
        /// Язык приложения для режима «авто» (название культуры: «ru», «en-US»; null: неизвестен): чат говорит на языке хозяина, а не Windows.
        /// Вызывается в UI-потоке при старте и после смены настроек; исключения и null приводят к языку Windows.
        /// </summary>
        public ChatHostBuilder HostLanguage(Func<string> language)
        {
            HostLanguageValue = language;
            return this;
        }

        public ChatHost Build()
        {
            if (ToolsFactory == null)
                throw new InvalidOperationException("Не заданы инструменты приложения: вызовите Tools(...) (пустой набор допустим).");
            return new ChatHost(this);
        }
    }
}
