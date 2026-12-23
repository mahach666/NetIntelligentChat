using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Localization;

namespace NetIntelligentChat.Core.Settings
{
    /// <summary>Identifiers of the built-in engine profiles.</summary>
    public static class EngineIds
    {
        /// <summary>The built-in agent: works inside the host process and starts no external programs. The default engine.</summary>
        public const string BuiltIn = "builtin";

        public const string OpenCode = "opencode";
        public const string Goose = "goose";

        /// <summary>Any ACP engine: the user gives the start command.</summary>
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

    /// <summary>A named value: an environment variable of an external engine (DEEPSEEK_API_KEY and so on) or an HTTP header of the built-in agent.</summary>
    public sealed class EnvVarSetting
    {
        public string Name { get; set; }
        public string Value { get; set; }

        /// <summary>The secret is stored on disk in protected form (DPAPI) and is not shown in the settings window.</summary>
        public bool Secret { get; set; }
    }

    /// <summary>
    /// A model provider for the built-in agent: the address of an OpenAI-compatible API (chat/completions), the key, headers and the model list cache.
    /// There can be several in the settings; the active one is chosen in the model picker.
    /// </summary>
    public sealed class BuiltInAgentSettings
    {
        public const string DefaultId = "default";

        /// <summary>A stable identifier: the settings and the chat header find the provider by it.</summary>
        public string Id { get; set; } = DefaultId;

        public string Name { get; set; } = "Provider";

        /// <summary>The API address without /chat/completions, for example https://api.openai.com/v1 or http://localhost:11434/v1.</summary>
        public string BaseUrl { get; set; }

        /// <summary>The API key. Stored on disk in protected form (DPAPI), never written to the log.</summary>
        public string ApiKey { get; set; }

        /// <summary>Extra request headers (api-key for Azure OpenAI, headers of a company gateway).</summary>
        public List<EnvVarSetting> Headers { get; set; } = new List<EnvVarSetting>();

        /// <summary>The model last selected for this provider.</summary>
        public string LastModel { get; set; }

        /// <summary>The model list received from the provider (GET /models). A cache for the drop-down list: an empty list is fine, the model name can be typed by hand.</summary>
        public List<string> Models { get; set; } = new List<string>();

        /// <summary>Wait for the answer: until the response headers and between the chunks of the stream.</summary>
        public int TimeoutSeconds { get; set; } = 120;

        /// <summary>How many "model → tools" rounds are allowed in one answer.</summary>
        public int MaxToolRounds { get; set; } = 15;

        /// <summary>Limit of the conversation history in characters (about a third of it is tokens). When exceeded, old turns are trimmed.</summary>
        public int ContextLimitChars { get; set; } = 240000;

        public double? Temperature { get; set; }
    }

    /// <summary>A folder the agent can reach with the file tools.</summary>
    public sealed class FolderGrant
    {
        public string Path { get; set; }

        /// <summary>Whether files may be changed. Every write is still confirmed with a card and requires the write mode.</summary>
        public bool Write { get; set; }
    }

    /// <summary>The look of the chat window.</summary>
    public static class ThemeModes
    {
        public const string Auto = "auto";
        public const string Light = "light";
        public const string Dark = "dark";

        /// <summary>Brings a value from the settings file to one of the three valid ones.</summary>
        public static string Normalize(string value)
        {
            var text = (value ?? "").Trim().ToLowerInvariant();
            return text == Light || text == Dark ? text : Auto;
        }
    }

    /// <summary>The agent's access to the computer's files. Off by default: the agent sees only the application.</summary>
    public sealed class FileAccessSettings
    {
        public bool Enabled { get; set; }

        public List<FolderGrant> Folders { get; set; } = new List<FolderGrant>();

        /// <summary>
        /// The agent may read files in any folder of the computer (the chat's own settings and history stay closed). Writing still needs a folder
        /// with the write right in <see cref="Folders"/> and, as always, a card for every change. Off by default.
        /// </summary>
        public bool ReadAnywhere { get; set; }

        /// <summary>How many kilobytes of a file the agent gets in one read.</summary>
        public int MaxReadKb { get; set; } = 256;
    }

    /// <summary>The agent's access to the network (the web_fetch tool). Off by default.</summary>
    public sealed class WebAccessSettings
    {
        public bool Enabled { get; set; }

        /// <summary>Hosts the agent visits without asking: names separated by commas or line breaks. The rest are confirmed with a card.</summary>
        public string AllowedHosts { get; set; }

        /// <summary>The agent visits any host without asking (the same as “*” in <see cref="AllowedHosts"/>). Off by default.</summary>
        public bool AllowAllHosts { get; set; }
    }

    /// <summary>
    /// The chat's own MCP server for external agents: a loopback HTTP endpoint that exposes the application's tools with the same
    /// access mode and confirmation cards. Off by default.
    /// </summary>
    public sealed class ExternalMcpSettings
    {
        public const int DefaultPort = 37500;
        public const int MinPort = 1024;
        public const int MaxPort = 65535;

        /// <summary>Whether the endpoint listens on 127.0.0.1. Off by default.</summary>
        public bool Enabled { get; set; }

        /// <summary>The TCP port on 127.0.0.1; the endpoint is <c>http://127.0.0.1:&lt;port&gt;/mcp</c>.</summary>
        public int Port { get; set; } = DefaultPort;

        /// <summary>An out-of-range port becomes the default one.</summary>
        public static int NormalizePort(int port) => port >= MinPort && port <= MaxPort ? port : DefaultPort;

        /// <summary>The endpoint address of a port; an out-of-range port gives the endpoint of the default port.</summary>
        public static string Endpoint(int port) => "http://127.0.0.1:" + NormalizePort(port).ToString(CultureInfo.InvariantCulture) + "/mcp";
    }

    /// <summary>Confirmation modes for calls to the tools of an external MCP server.</summary>
    public static class McpConfirm
    {
        /// <summary>Ask before every call.</summary>
        public const string Ask = "ask";

        /// <summary>Without asking only for the tools the server itself marked as read only.</summary>
        public const string ReadOnlyAuto = "readonly";

        /// <summary>Never ask (for trusted servers).</summary>
        public const string Never = "never";
    }

    /// <summary>
    /// An external MCP server: an extension of the agent's tool set. A server over the network (Url) or a local program (Command, only if
    /// the user separately allowed starting local servers).
    /// </summary>
    public sealed class McpServerSetting
    {
        public static McpServerSetting DeskDive(string path) => new McpServerSetting
        {
            Name = "deskdive", Command = path, Arguments = "mcp", Confirm = McpConfirm.Ask, Enabled = false,
        };

        internal bool IsDeskDive => string.Equals(Name, "deskdive", StringComparison.OrdinalIgnoreCase)
            || string.Equals(Command, "deskdive", StringComparison.OrdinalIgnoreCase)
            || string.Equals(Command, "deskdive.exe", StringComparison.OrdinalIgnoreCase)
            || Command?.EndsWith(@"\deskdive.exe", StringComparison.OrdinalIgnoreCase) == true;

        public string Id { get; set; } = Guid.NewGuid().ToString("N").Substring(0, 8);

        /// <summary>A short name: the prefix of the tool names (name_tool), Latin letters, digits, "_" and "-" only.</summary>
        public string Name { get; set; }

        public bool Enabled { get; set; } = true;

        /// <summary>The MCP address over HTTP (Streamable HTTP). If empty, <see cref="Command"/> is used.</summary>
        public string Url { get; set; }

        public List<EnvVarSetting> Headers { get; set; } = new List<EnvVarSetting>();

        /// <summary>A local MCP server program (stdio). Started only when <see cref="ChatSettings.AllowLocalMcpServers"/> is on.</summary>
        public string Command { get; set; }

        public string Arguments { get; set; }

        public List<EnvVarSetting> Environment { get; set; } = new List<EnvVarSetting>();

        public string Confirm { get; set; } = McpConfirm.Ask;

        /// <summary>
        /// The server is the user's knowledge base (for example EzRag). The agent is told to look in it first, to follow its documents over its
        /// own knowledge, and the rules the server hands out (the <c>get_rules</c> tool) go into the system prompt as binding.
        /// </summary>
        public bool KnowledgeBase { get; set; }
    }

    /// <summary>What the user typed for one external engine: path, arguments, model and environment. Kept per engine so switching engines does not mix them up.</summary>
    public sealed class EngineUserSettings
    {
        public string ExecutablePath { get; set; }
        public string ExtraArguments { get; set; }
        public string ModelId { get; set; }
        public string EffortId { get; set; }
        public List<EnvVarSetting> Environment { get; set; } = new List<EnvVarSetting>();

        public bool IsEmpty =>
            string.IsNullOrWhiteSpace(ExecutablePath) && string.IsNullOrWhiteSpace(ExtraArguments) && string.IsNullOrWhiteSpace(ModelId)
            && string.IsNullOrWhiteSpace(EffortId) && (Environment == null || Environment.Count == 0);
    }

    /// <summary>The chat settings of a Windows user. Stored outside the host's database, in %LocalAppData%\&lt;productId&gt;.</summary>
    public sealed class ChatSettings
    {
        public string EngineId { get; set; } = EngineIds.BuiltIn;

        /// <summary>Model providers of the built-in agent. The list is filled on the first access to <see cref="BuiltIn"/>.</summary>
        public List<BuiltInAgentSettings> Providers { get; set; } = new List<BuiltInAgentSettings>();

        public string ActiveProviderId { get; set; } = BuiltInAgentSettings.DefaultId;

        /// <summary>The active provider. If the list is empty, an empty default provider is created.</summary>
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

        /// <summary>The agent's access to the computer's files.</summary>
        public FileAccessSettings Files { get; set; } = new FileAccessSettings();

        /// <summary>The agent's access to the network.</summary>
        public WebAccessSettings Web { get; set; } = new WebAccessSettings();

        /// <summary>External MCP servers: extensions of the tool set.</summary>
        public List<McpServerSetting> McpServers { get; set; } = new List<McpServerSetting>();

        /// <summary>The chat's own MCP server for external agents on the loopback interface. Off by default.</summary>
        public ExternalMcpSettings ExternalMcp { get; set; } = new ExternalMcpSettings();

        /// <summary>
        /// Allow starting local MCP servers (child processes of the host). Off by default: many companies
        /// forbid running unapproved programs. Servers over the network (Url) do not depend on this setting.
        /// </summary>
        public bool AllowLocalMcpServers { get; set; }

        /// <summary>The look of the chat window: <see cref="ThemeModes"/>. "auto" follows the Windows app theme.</summary>
        public string Theme { get; set; } = ThemeModes.Auto;

        /// <summary>Interface language: "auto" (the host application's language, without it Windows), or a code from <see cref="LanguageCodes"/> ("en", "ru", …).</summary>
        public string Language { get; set; } = LanguageCodes.Auto;

        /// <summary>
        /// Allow the "No confirmations" item in the mode list (writes without cards). Off: no such item. The mode itself is not saved
        /// between runs: the chat always opens in <see cref="DefaultWriteMode"/>.
        /// </summary>
        public bool AllowUnattendedWrites { get; set; }

        /// <summary>
        /// Reasoning effort per model: the key is "provider/model" (<see cref="EffortKey"/>), the value is from <see cref="ReasoningEffort"/>.
        /// No entry or empty: the parameter is not sent and the model reasons as the provider intended.
        /// </summary>
        public Dictionary<string, string> ModelEfforts { get; set; } = new Dictionary<string, string>();

        /// <summary>Show the reasoning effort picker for any model, not only for those that look like reasoning models.</summary>
        public bool AlwaysShowEffort { get; set; }

        public static string EffortKey(string providerId, string model) => (providerId ?? "") + "/" + (model ?? "").Trim();

        /// <summary>The reasoning effort chosen for the model; empty if none.</summary>
        public string GetEffort(string providerId, string model)
        {
            if (ModelEfforts != null && ModelEfforts.TryGetValue(EffortKey(providerId, model), out var value))
                return ReasoningEffort.Normalize(value);
            return "";
        }

        /// <summary>Remembers the effort for a model. An empty value removes the entry.</summary>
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

        /// <summary>Keep the chat history on disk (encrypted, in the user's profile).</summary>
        public bool CheckHostUpdates { get; set; }
        public bool SaveHistory { get; set; } = true;

        /// <summary>How many chats to keep. Old ones are deleted.</summary>
        public int HistoryMaxChats { get; set; } = 200;

        /// <summary>Path to the engine's executable. Empty: search PATH and the usual places.</summary>
        public string ExecutablePath { get; set; }

        /// <summary>Extra start arguments. For "Custom engine" this is the whole command after the path, for example "acp --stdio".</summary>
        public string ExtraArguments { get; set; }

        /// <summary>The model, if the engine supports choosing it over ACP. Empty: the default model from the engine's settings.</summary>
        public string ModelId { get; set; }

        /// <summary>
        /// The reasoning effort of the external engine in its own words. Empty: as the engine decides. The built-in agent keeps its effort per model
        /// (<see cref="ModelEfforts"/>).
        /// </summary>
        public string EffortId { get; set; }

        /// <summary>The write mode when a chat is opened. Read only by default.</summary>
        public WriteMode DefaultWriteMode { get; set; } = WriteMode.ReadOnly;

        /// <summary>
        /// Double confirmation: before every tool call also ask the engine's permission (in the chat window).
        /// Off: the engine's permissions are confirmed automatically and writing is confirmed only by the card in the host.
        /// </summary>
        public bool AskAgentPermissions { get; set; }

        /// <summary>Extra instructions for the agent, added to the system prompt (company terminology and so on).</summary>
        public string ExtraInstructions { get; set; }

        /// <summary>
        /// JSON laid over the OpenCode configuration generated by the module (objects are merged, arrays are replaced).
        /// Needed for your own providers and gateway addresses: {"providers":{"my":{"settings":{"baseURL":"https://..."}}}}.
        /// </summary>
        public string OpenCodeConfigOverride { get; set; }

        public List<EnvVarSetting> Environment { get; set; } = new List<EnvVarSetting>();

        /// <summary>
        /// Per-engine copies of <see cref="ExecutablePath"/>, <see cref="ExtraArguments"/>, <see cref="ModelId"/>, <see cref="EffortId"/> and <see cref="Environment"/>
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
                EffortId = EffortId,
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
            if (EngineId == EngineIds.BuiltIn && engineId != EngineIds.BuiltIn && !string.IsNullOrWhiteSpace(ModelId))
                BuiltIn.LastModel = ModelId; // the flat field is about to hold the engine's model
            EngineId = engineId;
            if (engineId == EngineIds.BuiltIn)
                return;
            var values = EngineValues(engineId);
            ExecutablePath = values.ExecutablePath;
            ExtraArguments = values.ExtraArguments;
            ModelId = values.ModelId;
            EffortId = values.EffortId;
            Environment = (values.Environment ?? new List<EnvVarSetting>()).Select(e => new EnvVarSetting { Name = e.Name, Value = e.Value, Secret = e.Secret }).ToList();
        }

        /// <summary>Selects a model together with its provider of the built-in agent or its external engine.</summary>
        /// <param name="providerId">Only for the built-in agent.</param>
        public void ChooseModel(string engineId, string providerId, string model)
        {
            if (engineId != EngineId)
                ActivateEngine(engineId);
            ModelId = model;
            if (engineId != EngineIds.BuiltIn)
            {
                RememberEngine();
                return;
            }
            var provider = Providers.FirstOrDefault(p => p.Id == providerId) ?? BuiltIn;
            ActiveProviderId = provider.Id;
            provider.LastModel = model;
        }

        /// <summary>
        /// Databases (or other contexts) where the chat is allowed: names separated by commas or semicolons. Empty: any.
        /// Needed so that the chat cannot be opened in a production database by accident while it is being tried on demo data.
        /// </summary>
        public string AllowedDatabases { get; set; }

        /// <summary>The user's choice per group of the application's tools: the group id and whether it is on. No entry: the group's default.</summary>
        public Dictionary<string, bool> ToolGroups { get; set; } = new Dictionary<string, bool>();

        /// <summary>Whether a group of the application's tools is on. A group that is not in the host's profile counts as on.</summary>
        public bool IsToolGroupEnabled(ChatProfile profile, string id)
        {
            if (ToolGroups != null && ToolGroups.TryGetValue(id, out var chosen))
                return chosen;
            var group = profile?.ToolGroups?.FirstOrDefault(g => g.Id == id);
            return group?.EnabledByDefault ?? true;
        }

        /// <summary>The key in <see cref="ToolGroups"/> for a tool source (an application module, <see cref="Extensibility.IChatToolSource"/>).</summary>
        public static string ToolSourceKey(string id) => "source:" + id;

        /// <summary>Whether the user switched the tool source on. No entry: off, a plugged-in module gets nothing by itself.</summary>
        public bool IsToolSourceEnabled(string id) =>
            ToolGroups != null && ToolGroups.TryGetValue(ToolSourceKey(id), out var chosen) && chosen;

        /// <summary>
        /// The assembly each tool source came from when the user switched it on: source id and assembly name (empty: unknown). The permission belongs to
        /// that module, not to whoever takes the identifier later. No entry: switched on by an older version or by the host, any assembly will do.
        /// </summary>
        public Dictionary<string, string> ToolSourcePublishers { get; set; } = new Dictionary<string, string>();

        /// <summary>The tool sources the user has already been told about in the chat: <see cref="KnownToolSourceKey"/>.</summary>
        public List<string> KnownToolSources { get; set; } = new List<string>();

        public static string KnownToolSourceKey(string id, string publisher) => id + "@" + publisher;

        /// <summary>Whether the user switched on the tool source of this very assembly (null: unknown).</summary>
        public bool IsToolSourceEnabled(string id, string publisher) =>
            IsToolSourceEnabled(id) && (ToolSourcePublishers == null || !ToolSourcePublishers.TryGetValue(id, out var allowed)
                                        || string.Equals(allowed ?? "", publisher ?? "", StringComparison.OrdinalIgnoreCase));

        /// <summary>Stores the user's choice for a tool source together with the assembly it was made for.</summary>
        public void SetToolSource(string id, bool enabled, string publisher)
        {
            ToolGroups[ToolSourceKey(id)] = enabled;
            if (enabled)
                ToolSourcePublishers[id] = publisher ?? "";
            else
                ToolSourcePublishers.Remove(id);
        }

        public bool IsDatabaseAllowed(string database)
        {
            if (string.IsNullOrWhiteSpace(AllowedDatabases))
                return true;
            var allowed = AllowedDatabases.Split(new[] { ',', ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries).Select(d => d.Trim());
            return allowed.Any(d => string.Equals(d, database ?? "", StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Fields from the settings file that this version does not know. Needed to carry over the settings of a version that had a single "BuiltIn" block
        /// (see <see cref="ChatSettingsStore"/>): the saved address and key must not be lost on update.
        /// </summary>
        [JsonExtensionData]
        public IDictionary<string, JToken> ExtensionData { get; set; }

        public ChatSettings Clone() => JsonConvert.DeserializeObject<ChatSettings>(JsonConvert.SerializeObject(this));
    }

    /// <summary>Protection of secrets on disk. In the host module it is the DPAPI of the current Windows user.</summary>
    public interface ISecretProtector
    {
        string Protect(string plain);
        string Unprotect(string protectedValue);
    }

    /// <summary>For tests and systems without DPAPI: stores the value as is. Not used in production code.</summary>
    public sealed class PlainSecretProtector : ISecretProtector
    {
        public string Protect(string plain) => plain;
        public string Unprotect(string protectedValue) => protectedValue;
    }

    /// <summary>Reads and writes settings.json. Writes are atomic; a damaged file is moved aside and replaced with the defaults.</summary>
    public sealed class ChatSettingsStore
    {
        private const string SecretPrefix = "protected:";

        private readonly string _path;
        private readonly ISecretProtector _protector;
        private readonly Func<ChatSettings> _defaults;

        /// <param name="defaults">Settings of the first run (when there is no file or it is damaged): the host sets its own providers, theme, mode. Empty: the common values.</param>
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
                    // Could not move the file aside: it will be overwritten on the next save.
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

        /// <summary>Brings the lists to a working state after reading: fields missing from the file must not stay null.</summary>
        private static void Normalize(ChatSettings settings)
        {
            settings.Theme = ThemeModes.Normalize(settings.Theme);
            settings.Language = LanguageCodes.Normalize(settings.Language);
            settings.ModelEfforts = settings.ModelEfforts ?? new Dictionary<string, string>();
            settings.Environment = settings.Environment ?? new List<EnvVarSetting>();
            settings.ToolGroups = settings.ToolGroups ?? new Dictionary<string, bool>();
            settings.ToolSourcePublishers = settings.ToolSourcePublishers ?? new Dictionary<string, string>();
            settings.KnownToolSources = settings.KnownToolSources ?? new List<string>();
            settings.Providers = settings.Providers ?? new List<BuiltInAgentSettings>();
            settings.McpServers = settings.McpServers ?? new List<McpServerSetting>();
            NormalizeEngines(settings);
            MigrateSingleProvider(settings);
            settings.Files = settings.Files ?? new FileAccessSettings();
            settings.Files.Folders = settings.Files.Folders ?? new List<FolderGrant>();
            settings.Web = settings.Web ?? new WebAccessSettings();
            settings.ExternalMcp = settings.ExternalMcp ?? new ExternalMcpSettings();
            settings.ExternalMcp.Port = ExternalMcpSettings.NormalizePort(settings.ExternalMcp.Port);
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
            _ = settings.BuiltIn; // guarantees at least one provider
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
                    EffortId = settings.EffortId,
                    Environment = settings.Environment ?? new List<EnvVarSetting>(),
                };
                if (!legacy.IsEmpty && !string.IsNullOrEmpty(settings.EngineId))
                    settings.RememberEngine();
            }
        }

        /// <summary>Migration of the first version's settings: the single "BuiltIn" block (address, key, headers) becomes the first provider.</summary>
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

        /// <summary>Applies a transformation to all secrets: provider keys and values marked secret.</summary>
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
                // The settings file was copied to another computer or another account: the secret cannot be decrypted, the user will enter it again.
                return null;
            }
        }
    }
}
