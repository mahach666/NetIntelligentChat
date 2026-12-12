using System;
using System.Collections.Generic;
using System.Net.Http;
using NetIntelligentChat.Core.Agent;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Settings;

namespace NetIntelligentChat.Core.Host
{
    /// <summary>
    /// Подключаемая часть чата. Хозяин собирает чат из нужных модулей: без модуля его настроек нет в окне, а его инструментов у агента.
    /// Идентификаторы встроенных модулей: <see cref="ModuleIds"/>.
    /// </summary>
    public interface IChatModule
    {
        string Id { get; }
    }

    public static class ModuleIds
    {
        public const string Files = "files";
        public const string Web = "web";
        public const string McpExtensions = "mcp";
        public const string UserContent = "content";
        public const string ExternalEngines = "engines";
        public const string DataSets = "datasets";

        /// <summary>Sign in to a provider account (OAuth in the browser) instead of pasting an API key.</summary>
        public const string Accounts = "accounts";
        public const string ToolSources = "toolsources";
    }

    /// <summary>Модуль, который добавляет инструменты встроенному агенту. Вызывается при создании беседы по снимку настроек.</summary>
    public interface IToolModule : IChatModule
    {
        void ContributeTools(ToolModuleContext context);
    }

    /// <summary>Модуль со своими командами чата («/имя»).</summary>
    public interface ICommandModule : IChatModule
    {
        IReadOnlyList<Extensions.SlashCommand> Commands(ChatPaths paths);
    }

    /// <summary>Модуль, который создаёт соединение с агентом для движка не из ядра (внешний процесс).</summary>
    public interface IEngineModule : IChatModule
    {
        bool Handles(string engineId);

        IAgentConnection CreateConnection(EngineModuleContext context);
    }

    /// <summary>Всё, что модуль инструментов получает от хозяина.</summary>
    public sealed class ToolModuleContext
    {
        public ChatSettings Settings { get; set; }
        public ChatPaths Paths { get; set; }
        public IConfirmationService Confirmations { get; set; }
        public WriteModeSwitch Mode { get; set; }
        public Action<string, object> Log { get; set; }
        public IChatSink Sink { get; set; }
        public Func<HttpClient> Http { get; set; }

        /// <summary>Наборы результатов этой беседы; null, если модуль «Наборы результатов» не подключён.</summary>
        public Data.DataSetStore DataSets { get; set; }

        /// <summary>Клиент без автоматических перенаправлений: сеть и расширения проверяют каждый переход сами.</summary>
        public Func<HttpClient> HttpNoRedirect { get; set; }

        /// <summary>Поставщики инструментов в порядке приоритета; инструменты приложения уже стоят первыми.</summary>
        public IList<IMcpToolProvider> Providers { get; set; }

        /// <summary>Те из поставщиков, чьи ресурсы набор освобождает вместе с беседой.</summary>
        public IList<IMcpToolProvider> Owned { get; set; }

        /// <summary>Что включено сверх инструментов приложения: попадает в системный промпт.</summary>
        public PromptCapabilities Capabilities { get; set; }
    }

    /// <summary>Всё, что модуль внешних движков получает от хозяина.</summary>
    public sealed class EngineModuleContext
    {
        public ChatProfile Profile { get; set; }
        public ChatSettings Settings { get; set; }
        public ChatPaths Paths { get; set; }
        public IChatSink Sink { get; set; }
        public Action<string, object> Log { get; set; }
        public SecretRedactor Redactor { get; set; }

        /// <summary>Системный промпт с учётом включённых возможностей.</summary>
        public string SystemPrompt { get; set; }

        /// <summary>Инструменты приложения, которые движок получит через мост.</summary>
        public IMcpToolProvider HostTools { get; set; }

        public string Version { get; set; }
    }

    /// <summary>
    /// Необязательная часть поставщика инструментов приложения: полный перечень инструментов независимо от режима записи.
    /// Нужен внешним движкам, чтобы выдать права на чтение и запись по именам.
    /// </summary>
    public interface IToolCatalog
    {
        IReadOnlyList<McpToolDefinition> AllTools { get; }
    }
}

namespace NetIntelligentChat.Core.Host
{
    /// <summary>Движок нельзя запустить из-за настроек или сборки: нет файла, неверный JSON, нет модуля. Текст показывается пользователю как есть.</summary>
    public sealed class EngineConfigurationException : Exception
    {
        public EngineConfigurationException(string message) : base(message)
        {
        }
    }
}
