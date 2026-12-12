using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Localization;

namespace NetIntelligentChat.Core.Settings
{
    /// <summary>Идентификаторы встроенных профилей движка.</summary>
    public static class EngineIds
    {
        /// <summary>Встроенный агент: работает внутри процесса клиента, внешних программ не запускает. Движок по умолчанию.</summary>
        public const string BuiltIn = "builtin";

        public const string OpenCode = "opencode";
        public const string Goose = "goose";

        /// <summary>Любой ACP-движок: пользователь сам указывает команду запуска.</summary>
        public const string Custom = "custom";

        /// <summary>
        /// Names of engines that come from outside the core (the external engines module registers its CLI catalog here, so the
        /// core still compiles when that module is left out of the build).
        /// </summary>
        public static Func<string, string> NameResolver { get; set; }

        public static string DisplayName(string engineId)
        {
            switch (engineId)
            {
                case BuiltIn: return Loc.T("Built-in agent");
                case OpenCode: return "OpenCode";
                case Goose: return "Goose";
                default: return NameResolver?.Invoke(engineId) ?? Loc.T("Custom engine");
            }
        }
    }

    /// <summary>Именованное значение: переменная окружения внешнего движка (DEEPSEEK_API_KEY и т.п.) или HTTP-заголовок встроенного агента.</summary>
    public sealed class EnvVarSetting
    {
        public string Name { get; set; }
        public string Value { get; set; }

        /// <summary>Секрет хранится на диске в защищённом виде (DPAPI) и не показывается в окне настроек.</summary>
        public bool Secret { get; set; }
    }

    /// <summary>
    /// Провайдер модели для встроенного агента: адрес OpenAI-совместимого API (chat/completions), ключ, заголовки и кэш списка моделей.
    /// В настройках их может быть несколько; активный выбирается в окне выбора модели.
    /// </summary>
    public sealed class BuiltInAgentSettings
    {
        public const string DefaultId = "default";

        /// <summary>Стабильный идентификатор: по нему настройки и шапка чата находят провайдера.</summary>
        public string Id { get; set; } = DefaultId;

        public string Name { get; set; } = "Provider";

        /// <summary>Адрес API без /chat/completions, например https://api.openai.com/v1 или http://localhost:11434/v1.</summary>
        public string BaseUrl { get; set; }

        /// <summary>Ключ API. На диске хранится в защищённом виде (DPAPI), в журнал не попадает.</summary>
        public string ApiKey { get; set; }

        /// <summary>Дополнительные заголовки запроса (api-key для Azure OpenAI, заголовки шлюза компании).</summary>
        public List<EnvVarSetting> Headers { get; set; } = new List<EnvVarSetting>();

        /// <summary>Модель, выбранная у этого провайдера в последний раз.</summary>
        public string LastModel { get; set; }

        /// <summary>Список моделей, полученный у провайдера (GET /models). Кэш для выпадающего списка: пустой список допустим, имя модели можно ввести вручную.</summary>
        public List<string> Models { get; set; } = new List<string>();

        /// <summary>Ожидание ответа: до заголовков ответа и между фрагментами потока.</summary>
        public int TimeoutSeconds { get; set; } = 120;

        /// <summary>Сколько раундов «модель → инструменты» допустимо в одном ответе.</summary>
        public int MaxToolRounds { get; set; } = 15;

        /// <summary>Предел истории беседы в символах (около трети — токены). При превышении старые ходы вычищаются.</summary>
        public int ContextLimitChars { get; set; } = 240000;

        public double? Temperature { get; set; }
    }

    /// <summary>Папка, к которой агент получает доступ по файловым инструментам.</summary>
    public sealed class FolderGrant
    {
        public string Path { get; set; }

        /// <summary>Разрешено ли менять файлы. Каждая запись всё равно подтверждается карточкой и требует режима записи.</summary>
        public bool Write { get; set; }
    }

    /// <summary>Оформление окна чата.</summary>
    public static class ThemeModes
    {
        public const string Auto = "auto";
        public const string Light = "light";
        public const string Dark = "dark";

        /// <summary>Приводит значение из файла настроек к одному из трёх допустимых.</summary>
        public static string Normalize(string value)
        {
            var text = (value ?? "").Trim().ToLowerInvariant();
            return text == Light || text == Dark ? text : Auto;
        }
    }

    /// <summary>Доступ агента к файлам компьютера. По умолчанию выключен: агент видит только Pilot.</summary>
    public sealed class FileAccessSettings
    {
        public bool Enabled { get; set; }

        public List<FolderGrant> Folders { get; set; } = new List<FolderGrant>();

        /// <summary>Сколько килобайт файла агент получает за одно чтение.</summary>
        public int MaxReadKb { get; set; } = 256;
    }

    /// <summary>Доступ агента к сети (инструмент web_fetch). По умолчанию выключен.</summary>
    public sealed class WebAccessSettings
    {
        public bool Enabled { get; set; }

        /// <summary>Узлы, к которым агент ходит без вопроса: имена через запятую или перевод строки. Остальные подтверждаются карточкой.</summary>
        public string AllowedHosts { get; set; }
    }

    /// <summary>Режимы подтверждения вызовов инструментов внешнего сервера MCP.</summary>
    public static class McpConfirm
    {
        /// <summary>Спрашивать перед каждым вызовом.</summary>
        public const string Ask = "ask";

        /// <summary>Без вопроса только инструменты, которые сервер сам пометил как «только чтение».</summary>
        public const string ReadOnlyAuto = "readonly";

        /// <summary>Не спрашивать никогда (для доверенных серверов).</summary>
        public const string Never = "never";
    }

    /// <summary>
    /// Внешний сервер MCP: расширение набора инструментов агента. Сервер по сети (Url) или локальная программа (Command, только если
    /// пользователь отдельно разрешил запуск локальных серверов).
    /// </summary>
    public sealed class McpServerSetting
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N").Substring(0, 8);

        /// <summary>Короткое имя: префикс имён инструментов (имя_инструмент), только латиница, цифры, «_» и «-».</summary>
        public string Name { get; set; }

        public bool Enabled { get; set; } = true;

        /// <summary>Адрес MCP по HTTP (Streamable HTTP). Если пуст, используется <see cref="Command"/>.</summary>
        public string Url { get; set; }

        public List<EnvVarSetting> Headers { get; set; } = new List<EnvVarSetting>();

        /// <summary>Локальная программа сервера MCP (stdio). Запускается только при включённой настройке <see cref="ChatSettings.AllowLocalMcpServers"/>.</summary>
        public string Command { get; set; }

        public string Arguments { get; set; }

        public List<EnvVarSetting> Environment { get; set; } = new List<EnvVarSetting>();

        public string Confirm { get; set; } = McpConfirm.Ask;
    }

    /// <summary>What the user typed for one external engine: path, arguments, model and environment. Kept per engine so switching engines does not mix them up.</summary>
    public sealed class EngineUserSettings
    {
        public string ExecutablePath { get; set; }
        public string ExtraArguments { get; set; }
        public string ModelId { get; set; }
        public List<EnvVarSetting> Environment { get; set; } = new List<EnvVarSetting>();

        public bool IsEmpty =>
            string.IsNullOrWhiteSpace(ExecutablePath) && string.IsNullOrWhiteSpace(ExtraArguments) && string.IsNullOrWhiteSpace(ModelId)
            && (Environment == null || Environment.Count == 0);
    }

    /// <summary>Настройки чата пользователя Windows. Хранятся вне базы Pilot, в %LocalAppData%\PilotIntelligentChat.</summary>
    public sealed class ChatSettings
    {
        public string EngineId { get; set; } = EngineIds.BuiltIn;

        /// <summary>Провайдеры моделей встроенного агента. Список заполняется при первом обращении к <see cref="BuiltIn"/>.</summary>
        public List<BuiltInAgentSettings> Providers { get; set; } = new List<BuiltInAgentSettings>();

        public string ActiveProviderId { get; set; } = BuiltInAgentSettings.DefaultId;

        /// <summary>Активный провайдер. Если список пуст, создаётся пустой провайдер по умолчанию.</summary>
        [JsonIgnore]
        public BuiltInAgentSettings BuiltIn
        {
            get
            {
                if (Providers == null)
                    Providers = new List<BuiltInAgentSettings>();
                if (Providers.Count == 0)
                    Providers.Add(new BuiltInAgentSettings());
                return Providers.FirstOrDefault(p => p.Id == ActiveProviderId) ?? Providers[0];
            }
        }

        /// <summary>Доступ агента к файлам компьютера.</summary>
        public FileAccessSettings Files { get; set; } = new FileAccessSettings();

        /// <summary>Доступ агента к сети.</summary>
        public WebAccessSettings Web { get; set; } = new WebAccessSettings();

        /// <summary>Внешние серверы MCP: расширения набора инструментов.</summary>
        public List<McpServerSetting> McpServers { get; set; } = new List<McpServerSetting>();

        /// <summary>
        /// Разрешить запуск локальных серверов MCP (дочерние процессы клиента). Выключено по умолчанию: во многих компаниях
        /// запуск неутверждённых программ запрещён. Серверы по сети (Url) от этой настройки не зависят.
        /// </summary>
        public bool AllowLocalMcpServers { get; set; }

        /// <summary>Оформление окна чата: <see cref="ThemeModes"/>. «auto» следует за темой приложений Windows.</summary>
        public string Theme { get; set; } = ThemeModes.Auto;

        /// <summary>Язык интерфейса: «auto» (язык приложения-хозяина, а без него Windows), «ru» или «en» (<see cref="LanguageCodes"/>).</summary>
        public string Language { get; set; } = LanguageCodes.Auto;

        /// <summary>
        /// Разрешить в списке режимов пункт «Без подтверждений» (запись без карточек). Выключено: пункта нет. Сам режим между запусками
        /// не сохраняется: чат всегда открывается в <see cref="DefaultWriteMode"/>.
        /// </summary>
        public bool AllowUnattendedWrites { get; set; }

        /// <summary>
        /// Усилие рассуждения по моделям: ключ «провайдер/модель» (<see cref="EffortKey"/>), значение из <see cref="ReasoningEffort"/>.
        /// Нет записи или пусто: параметр не отправляется, модель рассуждает как задумал провайдер.
        /// </summary>
        public Dictionary<string, string> ModelEfforts { get; set; } = new Dictionary<string, string>();

        /// <summary>Показывать выбор усилия рассуждения для любой модели, а не только для тех, что похожи на рассуждающие.</summary>
        public bool AlwaysShowEffort { get; set; }

        public static string EffortKey(string providerId, string model) => (providerId ?? "") + "/" + (model ?? "").Trim();

        /// <summary>Усилие рассуждения, выбранное для модели; пусто, если не выбрано.</summary>
        public string GetEffort(string providerId, string model)
        {
            if (ModelEfforts != null && ModelEfforts.TryGetValue(EffortKey(providerId, model), out var value))
                return ReasoningEffort.Normalize(value);
            return "";
        }

        /// <summary>Запоминает усилие для модели. Пустое значение убирает запись.</summary>
        public void SetEffort(string providerId, string model, string effort)
        {
            ModelEfforts = ModelEfforts ?? new Dictionary<string, string>();
            var value = ReasoningEffort.Normalize(effort);
            var key = EffortKey(providerId, model);
            if (value.Length == 0)
                ModelEfforts.Remove(key);
            else
                ModelEfforts[key] = value;
        }

        /// <summary>Хранить историю чатов на диске (зашифрованно, в профиле пользователя).</summary>
        public bool SaveHistory { get; set; } = true;

        /// <summary>Сколько чатов хранить. Старые удаляются.</summary>
        public int HistoryMaxChats { get; set; } = 200;

        /// <summary>Путь к исполняемому файлу движка. Пусто: искать в PATH и привычных местах.</summary>
        public string ExecutablePath { get; set; }

        /// <summary>Дополнительные аргументы запуска. Для «Свой движок» это вся команда после пути, например «acp --stdio».</summary>
        public string ExtraArguments { get; set; }

        /// <summary>Модель, если движок поддерживает выбор по ACP. Пусто: модель по умолчанию из настроек движка.</summary>
        public string ModelId { get; set; }

        /// <summary>Режим записи при открытии чата. По умолчанию «Только чтение».</summary>
        public WriteMode DefaultWriteMode { get; set; } = WriteMode.ReadOnly;

        /// <summary>
        /// Двойное подтверждение: перед каждым вызовом инструмента спрашивать разрешение ещё и у движка (в окне чата).
        /// Выключено: разрешения движка подтверждаются автоматически, а запись подтверждает только карточка в клиенте Pilot.
        /// </summary>
        public bool AskAgentPermissions { get; set; }

        /// <summary>Дополнительные инструкции для агента, добавляются к системному промпту (терминология компании и т.п.).</summary>
        public string ExtraInstructions { get; set; }

        /// <summary>
        /// JSON, который накладывается поверх конфигурации OpenCode, сгенерированной модулем (слияние объектов, массивы заменяются).
        /// Нужен для своих провайдеров и адресов шлюза: {"providers":{"my":{"settings":{"baseURL":"https://..."}}}}.
        /// </summary>
        public string OpenCodeConfigOverride { get; set; }

        public List<EnvVarSetting> Environment { get; set; } = new List<EnvVarSetting>();

        /// <summary>
        /// Per-engine copies of <see cref="ExecutablePath"/>, <see cref="ExtraArguments"/>, <see cref="ModelId"/> and <see cref="Environment"/>
        /// (key: engine id). The flat fields above always hold the values of the engine that is selected now; this map remembers the others.
        /// </summary>
        public Dictionary<string, EngineUserSettings> EngineSettings { get; set; } = new Dictionary<string, EngineUserSettings>();

        /// <summary>
        /// Let the CLI engines that are not installed run through <c>npx -y package</c>. Off by default: it downloads and runs code
        /// from the npm registry, which many companies do not allow.
        /// </summary>
        public bool AllowPackageRunners { get; set; }

        /// <summary>Stores the flat engine fields under the selected engine's id (nothing for the built-in agent).</summary>
        public void RememberEngine()
        {
            if (string.IsNullOrEmpty(EngineId) || EngineId == EngineIds.BuiltIn)
                return;
            EngineSettings = EngineSettings ?? new Dictionary<string, EngineUserSettings>();
            EngineSettings[EngineId] = new EngineUserSettings
            {
                ExecutablePath = ExecutablePath,
                ExtraArguments = ExtraArguments,
                ModelId = ModelId,
                Environment = (Environment ?? new List<EnvVarSetting>()).Select(e => new EnvVarSetting { Name = e.Name, Value = e.Value, Secret = e.Secret }).ToList(),
            };
        }

        /// <summary>The remembered values of an engine, or empty ones when the user has not configured it yet.</summary>
        public EngineUserSettings EngineValues(string engineId) =>
            engineId != null && EngineSettings != null && EngineSettings.TryGetValue(engineId, out var values) && values != null ? values : new EngineUserSettings();

        /// <summary>Selects another engine: remembers the current engine's fields and loads the new engine's fields into the flat ones.</summary>
        public void ActivateEngine(string engineId)
        {
            RememberEngine();
            EngineId = engineId;
            if (engineId == EngineIds.BuiltIn)
                return;
            var values = EngineValues(engineId);
            ExecutablePath = values.ExecutablePath;
            ExtraArguments = values.ExtraArguments;
            ModelId = values.ModelId;
            Environment = (values.Environment ?? new List<EnvVarSetting>()).Select(e => new EnvVarSetting { Name = e.Name, Value = e.Value, Secret = e.Secret }).ToList();
        }

        /// <summary>
        /// Базы Pilot, в которых чат разрешён: имена через запятую или точку с запятой. Пусто: любая база.
        /// Нужно, чтобы чат нельзя было случайно открыть в рабочей базе, пока он проверяется на демо-данных.
        /// </summary>
        public string AllowedDatabases { get; set; }

        /// <summary>Выбор пользователя по группам инструментов приложения: идентификатор группы и включена ли она. Нет записи: значение по умолчанию группы.</summary>
        public Dictionary<string, bool> ToolGroups { get; set; } = new Dictionary<string, bool>();

        /// <summary>Включена ли группа инструментов приложения. Группа, которой нет в профиле хозяина, считается включённой.</summary>
        public bool IsToolGroupEnabled(ChatProfile profile, string id)
        {
            if (ToolGroups != null && ToolGroups.TryGetValue(id, out var chosen))
                return chosen;
            var group = profile?.ToolGroups?.FirstOrDefault(g => g.Id == id);
            return group?.EnabledByDefault ?? true;
        }

        /// <summary>Ключ в <see cref="ToolGroups"/> для источника инструментов (модуль приложения, <see cref="Extensibility.IChatToolSource"/>).</summary>
        public static string ToolSourceKey(string id) => "source:" + id;

        /// <summary>Включил ли пользователь источник инструментов. Нет записи: выключен, подключённый модуль сам ничего не получает.</summary>
        public bool IsToolSourceEnabled(string id) =>
            ToolGroups != null && ToolGroups.TryGetValue(ToolSourceKey(id), out var chosen) && chosen;

        public bool IsDatabaseAllowed(string database)
        {
            if (string.IsNullOrWhiteSpace(AllowedDatabases))
                return true;
            var allowed = AllowedDatabases.Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries).Select(d => d.Trim());
            return allowed.Any(d => string.Equals(d, database ?? "", StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Поля из файла настроек, которых нет в этой версии. Нужны для переноса настроек версии, где был один блок «BuiltIn»
        /// (см. <see cref="ChatSettingsStore"/>): сохранённый адрес и ключ не должны пропадать при обновлении.
        /// </summary>
        [JsonExtensionData]
        public IDictionary<string, JToken> ExtensionData { get; set; }

        public ChatSettings Clone() => JsonConvert.DeserializeObject<ChatSettings>(JsonConvert.SerializeObject(this));
    }

    /// <summary>Защита секретов на диске. В модуле клиента — DPAPI текущего пользователя Windows.</summary>
    public interface ISecretProtector
    {
        string Protect(string plain);
        string Unprotect(string protectedValue);
    }

    /// <summary>Для тестов и систем без DPAPI: хранит значение как есть. В боевом коде не используется.</summary>
    public sealed class PlainSecretProtector : ISecretProtector
    {
        public string Protect(string plain) => plain;
        public string Unprotect(string protectedValue) => protectedValue;
    }

    /// <summary>Чтение и запись settings.json. Запись атомарная, битый файл откладывается в сторону и заменяется настройками по умолчанию.</summary>
    public sealed class ChatSettingsStore
    {
        private const string SecretPrefix = "protected:";

        private readonly string _path;
        private readonly ISecretProtector _protector;
        private readonly Func<ChatSettings> _defaults;

        /// <param name="defaults">Настройки первого запуска (когда файла нет или он повреждён): хозяин задаёт свои провайдеры, тему, режим. Пусто: общие значения.</param>
        public ChatSettingsStore(string path, ISecretProtector protector, Func<ChatSettings> defaults = null)
        {
            _path = path;
            _protector = protector;
            _defaults = defaults;
        }

        private ChatSettings Defaults()
        {
            var settings = _defaults?.Invoke() ?? new ChatSettings();
            Normalize(settings);
            return settings;
        }

        public string Path => _path;

        public ChatSettings Load()
        {
            if (!File.Exists(_path))
                return Defaults();
            try
            {
                var settings = JsonConvert.DeserializeObject<ChatSettings>(File.ReadAllText(_path)) ?? Defaults();
                Normalize(settings);
                TransformSecrets(settings, Reveal);
                return settings;
            }
            catch (Exception ex) when (ex is JsonException || ex is IOException)
            {
                try
                {
                    File.Move(_path, _path + ".bad-" + DateTime.Now.ToString("yyyyMMddHHmmss"));
                }
                catch (IOException)
                {
                    // Не получилось отложить файл: перезапишем при следующем сохранении.
                }
                return Defaults();
            }
        }

        public void Save(ChatSettings settings)
        {
            var copy = settings.Clone();
            Normalize(copy);
            TransformSecrets(copy, value => string.IsNullOrEmpty(value) ? value : Conceal(value));

            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(_path));
            var temp = _path + ".tmp";
            File.WriteAllText(temp, JsonConvert.SerializeObject(copy, Formatting.Indented));
            if (File.Exists(_path))
                File.Replace(temp, _path, null);
            else
                File.Move(temp, _path);
        }

        /// <summary>Приводит списки к рабочему виду после чтения: отсутствующие в файле поля не должны оставаться null.</summary>
        private static void Normalize(ChatSettings settings)
        {
            settings.Theme = ThemeModes.Normalize(settings.Theme);
            settings.Language = LanguageCodes.Normalize(settings.Language);
            settings.ModelEfforts = settings.ModelEfforts ?? new Dictionary<string, string>();
            settings.Environment = settings.Environment ?? new List<EnvVarSetting>();
            settings.Providers = settings.Providers ?? new List<BuiltInAgentSettings>();
            settings.McpServers = settings.McpServers ?? new List<McpServerSetting>();
            NormalizeEngines(settings);
            MigrateSingleProvider(settings);
            settings.Files = settings.Files ?? new FileAccessSettings();
            settings.Files.Folders = settings.Files.Folders ?? new List<FolderGrant>();
            settings.Web = settings.Web ?? new WebAccessSettings();
            foreach (var provider in settings.Providers)
            {
                provider.Headers = provider.Headers ?? new List<EnvVarSetting>();
                provider.Models = provider.Models ?? new List<string>();
            }
            foreach (var server in settings.McpServers)
            {
                server.Headers = server.Headers ?? new List<EnvVarSetting>();
                server.Environment = server.Environment ?? new List<EnvVarSetting>();
            }
            _ = settings.BuiltIn; // гарантирует хотя бы одного провайдера
        }

        /// <summary>
        /// Per-engine settings: a file written before they existed keeps the flat fields of the selected engine, so they become that engine's entry.
        /// </summary>
        private static void NormalizeEngines(ChatSettings settings)
        {
            settings.EngineSettings = settings.EngineSettings ?? new Dictionary<string, EngineUserSettings>();
            foreach (var key in settings.EngineSettings.Where(p => p.Value == null).Select(p => p.Key).ToList())
                settings.EngineSettings.Remove(key);
            foreach (var values in settings.EngineSettings.Values)
                values.Environment = values.Environment ?? new List<EnvVarSetting>();
            if (settings.EngineId != EngineIds.BuiltIn && !settings.EngineSettings.ContainsKey(settings.EngineId ?? ""))
            {
                var legacy = new EngineUserSettings
                {
                    ExecutablePath = settings.ExecutablePath,
                    ExtraArguments = settings.ExtraArguments,
                    ModelId = settings.ModelId,
                    Environment = settings.Environment ?? new List<EnvVarSetting>(),
                };
                if (!legacy.IsEmpty && !string.IsNullOrEmpty(settings.EngineId))
                    settings.RememberEngine();
            }
        }

        /// <summary>Перенос настроек первой версии: один блок «BuiltIn» (адрес, ключ, заголовки) становится первым провайдером.</summary>
        private static void MigrateSingleProvider(ChatSettings settings)
        {
            if (settings.ExtensionData == null || !settings.ExtensionData.TryGetValue("BuiltIn", out var legacyToken))
                return;
            settings.ExtensionData.Remove("BuiltIn");
            if (settings.Providers.Count > 0 || !(legacyToken is JObject legacyObject))
                return;

            BuiltInAgentSettings legacy;
            try
            {
                legacy = legacyObject.ToObject<BuiltInAgentSettings>();
            }
            catch (JsonException)
            {
                return;
            }
            if (legacy == null)
                return;
            legacy.Id = BuiltInAgentSettings.DefaultId;
            var preset = ProviderPreset.All.FirstOrDefault(p => string.Equals(p.BaseUrl, (legacy.BaseUrl ?? "").TrimEnd('/'), StringComparison.OrdinalIgnoreCase));
            legacy.Name = preset?.Name ?? "Provider";
            if (string.IsNullOrWhiteSpace(legacy.LastModel))
                legacy.LastModel = settings.ModelId;
            settings.Providers.Add(legacy);
            settings.ActiveProviderId = legacy.Id;
        }

        /// <summary>Применяет преобразование ко всем секретам: ключам провайдеров и значениям, помеченным секретными.</summary>
        private static void TransformSecrets(ChatSettings settings, Func<string, string> transform)
        {
            foreach (var item in AllSecretItems(settings).Where(e => e.Secret && e.Value != null))
                item.Value = transform(item.Value);
            foreach (var provider in settings.Providers)
                provider.ApiKey = transform(provider.ApiKey);
        }

        private static IEnumerable<EnvVarSetting> AllSecretItems(ChatSettings settings) =>
            settings.Environment
                .Concat(settings.EngineSettings.Values.SelectMany(e => e.Environment ?? new List<EnvVarSetting>()))
                .Concat(settings.Providers.SelectMany(p => p.Headers))
                .Concat(settings.McpServers.SelectMany(m => m.Headers.Concat(m.Environment)));

        private string Conceal(string value) => string.IsNullOrEmpty(value) ? value : SecretPrefix + _protector.Protect(value);

        private string Reveal(string value) =>
            value != null && value.StartsWith(SecretPrefix, StringComparison.Ordinal) ? SafeUnprotect(value.Substring(SecretPrefix.Length)) : value;

        private string SafeUnprotect(string value)
        {
            try
            {
                return _protector.Unprotect(value);
            }
            catch (Exception)
            {
                // Файл настроек скопирован на другой компьютер или в другую учётную запись: секрет не расшифровать, пользователь введёт заново.
                return null;
            }
        }
    }
}
