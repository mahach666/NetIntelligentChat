using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Settings;
using NetIntelligentChat.Core.Tools;
using NetIntelligentChat.Wpf.Hosting;
#if NIC_ENGINES
using NetIntelligentChat.Wpf.Modules;
#endif

namespace NetIntelligentChat.Demo
{
    /// <summary>
    /// Образец подключения чата к приложению: профиль (тексты и имя), инструменты, контекст, место показа, набор модулей.
    /// Свой хозяин (Pilot, Revit) делает то же самое со своими данными.
    /// </summary>
    internal static class DemoChat
    {
        /// <summary>Английские тексты образца: чат показывает их, когда язык интерфейса английский. Свой хозяин делает то же через Loc.Register.</summary>
        private static readonly System.Collections.Generic.Dictionary<string, string> English = new System.Collections.Generic.Dictionary<string, string>
        {
            ["Спросите агента о заметках или времени…"] = "Ask the agent about notes or the time…",
            ["Это пробное приложение: у агента три учебных инструмента, чтобы посмотреть, как выглядит и работает чат."] = "This is a demo application: the agent has three sample tools so you can see how the chat looks and works.",
            ["Проект"] = "Project",
            ["без проекта"] = "no project",
            ["Заметки"] = "Notes",
            ["Агент видит заметки этого приложения."] = "The agent sees the notes of this application.",
            ["Запись включена: агент сможет добавлять заметки. Каждое добавление подтверждается карточкой."] = "Writing is on: the agent can add notes. Every addition is confirmed with a card.",
            ["Любое добавление заметки выполняется только после вашего подтверждения."] = "Any note is added only after your confirmation.",
            ["Проекты, где чат разрешён (имена через запятую; пусто: любой)"] = "Projects where the chat is allowed (names separated by commas; empty: any)",
            ["Чат отключён для проекта «{0}». Разрешённые проекты: {1}"] = "The chat is disabled for project “{0}”. Allowed projects: {1}",
            ["Который час?"] = "What time is it?",
            ["Агент вызовет инструмент get_time"] = "The agent will call the get_time tool",
            ["Который сейчас час?"] = "What time is it now?",
            ["Мои заметки"] = "My notes",
            ["Список заметок приложения"] = "The application's notes",
            ["Покажи мои заметки"] = "Show my notes",
            ["Добавить заметку"] = "Add a note",
            ["Нужна запись: появится карточка подтверждения"] = "Needs write access: a confirmation card will appear",
            ["Добавь заметку: "] = "Add a note: ",
            ["Что ты умеешь?"] = "What can you do?",
            ["Кратко о доступных инструментах"] = "A short list of the available tools",
            ["Какие у тебя есть инструменты?"] = "What tools do you have?",
        };

        public static ChatProfile Profile()
        {
            NetIntelligentChat.Core.Localization.Loc.Register("en", English);
            return CreateProfile();
        }

        private static ChatProfile CreateProfile() => new ChatProfile
        {
            ProductId = "NetIntelligentChat.Demo",
            AppName = "пробное приложение",
            Title = "Чат с ИИ",
            Version = "0.1.0",
            ToolServerName = "demo",
            OfferUnattendedWrites = true,
            AutomationPrefix = "NetChat",
            SystemPrompt =
                "Ты ассистент в пробном приложении. Отвечай по-русски, кратко и по делу.\n" +
                "Время узнавай инструментом get_time, заметки читай инструментом list_notes. Новую заметку добавляй инструментом add_note: " +
                "он доступен, только если пользователь включил запись, и каждое добавление подтверждается карточкой.",
            Branding = new ChatBranding
            {
                InputPlaceholder = "Спросите агента о заметках или времени…",
                WelcomeTitle = "How can I help?",
                WelcomeSubtitle = "Это пробное приложение: у агента три учебных инструмента, чтобы посмотреть, как выглядит и работает чат.",
                ContextLabel = "Проект",
                ContextFallback = "без проекта",
                AccessHostName = "Заметки",
                AccessHostLine = "Агент видит заметки этого приложения.",
                WriteOnNotice = "Запись включена: агент сможет добавлять заметки. Каждое добавление подтверждается карточкой.",
                WriteConfirmationNote = "Любое добавление заметки выполняется только после вашего подтверждения.",
                AllowedContextLabel = "Проекты, где чат разрешён (имена через запятую; пусто: любой)",
                BuiltInEngineLabel = "Built-in agent (inside the application, no external programs)",
                ContextDisabledFormat = "Чат отключён для проекта «{0}». Разрешённые проекты: {1}",
                Suggestions = new[]
                {
                    new ChatSuggestion("Который час?", "Агент вызовет инструмент get_time", "Который сейчас час?", true),
                    new ChatSuggestion("Мои заметки", "Список заметок приложения", "Покажи мои заметки", true),
                    new ChatSuggestion("Добавить заметку", "Нужна запись: появится карточка подтверждения", "Добавь заметку: ", false),
                    new ChatSuggestion("Что ты умеешь?", "Кратко о доступных инструментах", "Какие у тебя есть инструменты?", true),
                },
            },
        };

        /// <summary>Собирает хозяина чата для пробного приложения. <paramref name="dataRoot"/>: где хранить настройки (пусто: %LocalAppData%).</summary>
        public static ChatHost Create(Dispatcher ui, IChatSurface surface, string dataRoot = null, string project = "Склад-2025", ISecretProtector protector = null)
        {
            var notes = new System.Collections.Generic.List<string> { "Позвонить поставщику", "Проверить чертежи листа 12" };
            var builder = new ChatHostBuilder(Profile(), ui)
                .Context(new ChatContext(project, "demo.local"))
                .Surface(surface)
                .Tools(services => new ToolSet(services.Mode, services.Confirmations, services.Log)
                    .Read("get_time", "Текущие дата и время на компьютере пользователя.", ToolArgs.Schema(new JObject()),
                        (args, ct) => Task.FromResult<object>(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")))
                    .Read("list_notes", "Список заметок приложения.", ToolArgs.Schema(new JObject()),
                        (args, ct) => Task.FromResult<object>(notes.ToArray()))
                    .Write("add_note", "Добавляет заметку в приложение.",
                        ToolArgs.Schema(new JObject { ["text"] = ToolArgs.Str("Текст заметки") }, "text"),
                        args => new ConfirmationRequest { Title = "добавить заметку", Lines = new[] { "Текст: " + ToolArgs.Required(args, "text") } },
                        (args, ct) =>
                        {
                            notes.Add(ToolArgs.Required(args, "text"));
                            return Task.FromResult<object>(new { ok = true, total = notes.Count });
                        },
                        args => "Заметка: " + (string)args["text"]))
                .StandardModules();
#if NIC_ENGINES
            builder.Module(new ExternalEnginesModule());
#endif
            if (dataRoot != null)
                builder.DataRoot(dataRoot);
            if (protector != null)
                builder.Protector(protector);
            return builder.Build();
        }
    }
}
