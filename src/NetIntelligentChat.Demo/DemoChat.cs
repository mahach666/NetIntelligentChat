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
    /// A sample of connecting the chat to an application: the profile (texts and name), tools, context, surface, set of modules.
    /// A real host (Pilot, Revit) does the same with its own data.
    /// </summary>
    internal static class DemoChat
    {
        /// <summary>Russian translations of the sample's texts: the chat shows them when the interface language is Russian. A real host does the same through Loc.Register.</summary>
        private static readonly System.Collections.Generic.Dictionary<string, string> Russian = new System.Collections.Generic.Dictionary<string, string>
        {
            ["Ask the agent about notes or the time…"] = "Спросите агента о заметках или времени…",
            ["This is a demo application: the agent has three sample tools so you can see how the chat looks and works."] = "Это пробное приложение: у агента три учебных инструмента, чтобы посмотреть, как выглядит и работает чат.",
            ["Project"] = "Проект",
            ["no project"] = "без проекта",
            ["Notes"] = "Заметки",
            ["The agent sees the notes of this application."] = "Агент видит заметки этого приложения.",
            ["Writing is on: the agent can add notes. Every addition is confirmed with a card."] = "Запись включена: агент сможет добавлять заметки. Каждое добавление подтверждается карточкой.",
            ["Any note is added only after your confirmation."] = "Любое добавление заметки выполняется только после вашего подтверждения.",
            ["Projects where the chat is allowed (names separated by commas; empty: any)"] = "Проекты, где чат разрешён (имена через запятую; пусто: любой)",
            ["The chat is disabled for project “{0}”. Allowed projects: {1}"] = "Чат отключён для проекта «{0}». Разрешённые проекты: {1}",
            ["What time is it?"] = "Который час?",
            ["The agent will call the get_time tool"] = "Агент вызовет инструмент get_time",
            ["What time is it now?"] = "Который сейчас час?",
            ["My notes"] = "Мои заметки",
            ["The application's notes"] = "Список заметок приложения",
            ["Show my notes"] = "Покажи мои заметки",
            ["Add a note"] = "Добавить заметку",
            ["Needs write access: a confirmation card will appear"] = "Нужна запись: появится карточка подтверждения",
            ["Add a note: "] = "Добавь заметку: ",
            ["What can you do?"] = "Что ты умеешь?",
            ["A short list of the available tools"] = "Кратко о доступных инструментах",
            ["What tools do you have?"] = "Какие у тебя есть инструменты?",
        };

        public static ChatProfile Profile()
        {
            NetIntelligentChat.Core.Localization.Loc.Register("ru", Russian);
            return CreateProfile();
        }

        private static ChatProfile CreateProfile() => new ChatProfile
        {
            ProductId = "NetIntelligentChat.Demo",
            AppName = "the demo application",
            Title = "AI chat",
            Version = "0.1.0",
            ToolServerName = "demo",
            OfferUnattendedWrites = true,
            AutomationPrefix = "NetChat",
            SystemPrompt =
                "You are an assistant in the demo application. Be brief and to the point.\n" +
                "Get the time with the get_time tool, read notes with the list_notes tool. Add a new note with the add_note tool: " +
                "it is available only if the user turned writing on, and every addition is confirmed with a card.",
            Branding = new ChatBranding
            {
                InputPlaceholder = "Ask the agent about notes or the time…",
                WelcomeTitle = "How can I help?",
                WelcomeSubtitle = "This is a demo application: the agent has three sample tools so you can see how the chat looks and works.",
                ContextLabel = "Project",
                ContextFallback = "no project",
                AccessHostName = "Notes",
                AccessHostLine = "The agent sees the notes of this application.",
                WriteOnNotice = "Writing is on: the agent can add notes. Every addition is confirmed with a card.",
                WriteConfirmationNote = "Any note is added only after your confirmation.",
                AllowedContextLabel = "Projects where the chat is allowed (names separated by commas; empty: any)",
                BuiltInEngineLabel = "Built-in agent (inside the application, no external programs)",
                ContextDisabledFormat = "The chat is disabled for project “{0}”. Allowed projects: {1}",
                Suggestions = new[]
                {
                    new ChatSuggestion("What time is it?", "The agent will call the get_time tool", "What time is it now?", true),
                    new ChatSuggestion("My notes", "The application's notes", "Show my notes", true),
                    new ChatSuggestion("Add a note", "Needs write access: a confirmation card will appear", "Add a note: ", false),
                    new ChatSuggestion("What can you do?", "A short list of the available tools", "What tools do you have?", true),
                },
            },
        };

        /// <summary>Assembles the chat host for the demo application. <paramref name="dataRoot"/>: where to keep the settings (empty: %LocalAppData%).</summary>
        public static ChatHost Create(Dispatcher ui, IChatSurface surface, string dataRoot = null, string project = "Warehouse-2025", ISecretProtector protector = null)
        {
            var notes = new System.Collections.Generic.List<string> { "Call the supplier", "Check the drawings of sheet 12" };
            var builder = new ChatHostBuilder(Profile(), ui)
                .Context(new ChatContext(project, "demo.local"))
                .Surface(surface)
                .Tools(services => new ToolSet(services.Mode, services.Confirmations, services.Log)
                    .Read("get_time", "The current date and time on the user's computer.", ToolArgs.Schema(new JObject()),
                        (args, ct) => Task.FromResult<object>(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")))
                    .Read("list_notes", "The application's notes.", ToolArgs.Schema(new JObject()),
                        (args, ct) => Task.FromResult<object>(notes.ToArray()))
                    .Write("add_note", "Adds a note to the application.",
                        ToolArgs.Schema(new JObject { ["text"] = ToolArgs.Str("The note text") }, "text"),
                        args => new ConfirmationRequest { Title = "add a note", Lines = new[] { "Text: " + ToolArgs.Required(args, "text") } },
                        (args, ct) =>
                        {
                            notes.Add(ToolArgs.Required(args, "text"));
                            return Task.FromResult<object>(new { ok = true, total = notes.Count });
                        },
                        args => "Note: " + (string)args["text"]))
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
