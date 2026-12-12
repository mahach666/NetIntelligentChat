using NetIntelligentChat.Core.Rpc;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Settings;
using NetIntelligentChat.Core.Localization;

namespace NetIntelligentChat.Core.Acp
{
    /// <summary>Всё, что нужно, чтобы собрать запуск движка.</summary>
    public sealed class EngineBuildContext
    {
        public ChatSettings Settings { get; set; }
        public ChatPaths Paths { get; set; }

        /// <summary>Приложение-хозяин: имя набора инструментов для движка, переменные окружения, которые движку не отдаются, тексты промпта.</summary>
        public ChatProfile Profile { get; set; } = new ChatProfile();

        /// <summary>Исполняемый файл моста к приложению (nic-bridge.exe).</summary>
        public string BridgePath { get; set; }

        public IReadOnlyList<string> ReadTools { get; set; } = new string[0];
        public IReadOnlyList<string> WriteTools { get; set; } = new string[0];

        /// <summary>Окружение процесса приложения: переменные с префиксами из <see cref="ChatProfile.SecretEnvironmentPrefixes"/> в окружение агента не попадают.</summary>
        public IDictionary<string, string> HostEnvironment { get; set; } = new Dictionary<string, string>();

        public string PathVariable { get; set; }
        public IEnumerable<string> ExtraDirectories { get; set; } = new string[0];

        /// <summary>Для тестов: подмена поиска исполняемого файла.</summary>
        public Func<string, string, string> Locate { get; set; }

        /// <summary>Agent CLIs that can be selected besides OpenCode and Goose (built-in list plus the user's <c>engines.json</c>). Null: the built-in list.</summary>
        public IReadOnlyList<CliEngine> Catalog { get; set; }
    }

    /// <summary>Собирает запуск встроенных профилей движков: OpenCode, Goose и «свой» ACP-движок.</summary>
    public static class EngineProfiles
    {
        public static EngineLaunch Build(EngineBuildContext context)
        {
            var settings = context.Settings ?? new ChatSettings();
            var executable = (context.Locate ?? ((id, explicitPath) => EngineLocator.Find(id, explicitPath, context.PathVariable, context.ExtraDirectories)))
                (settings.EngineId, settings.ExecutablePath);
            switch (settings.EngineId)
            {
                case EngineIds.OpenCode:
                    return OpenCodeProfile.Build(context, Require(executable, "OpenCode", settings.ExecutablePath));
                case EngineIds.Goose:
                    return GooseProfile.Build(context, Require(executable, "Goose", settings.ExecutablePath));
                case EngineIds.Custom:
                    return CustomProfile.Build(context, executable);
                case EngineIds.BuiltIn:
                    throw new EngineConfigurationException(Loc.T("The built-in agent runs inside the client and is not started as an external process."));
                default:
                    var cli = CliCatalog.Find(context.Catalog ?? CliCatalog.BuiltIn, settings.EngineId);
                    if (cli != null)
                        return CliProfile.Build(context, cli);
                    throw new EngineConfigurationException(Loc.F("Unknown engine in settings: {0}", settings.EngineId));
            }
        }

        public static string DisplayName(string engineId) => EngineIds.DisplayName(engineId);

        internal static string Require(string path, string name, string configured)
        {
            if (path != null)
                return path;
            throw new EngineConfigurationException(string.IsNullOrWhiteSpace(configured)
                ? Loc.F("{0} was not found in PATH or the usual install folders. Install the engine and set its path in the chat settings.", name)
                : Loc.F("{0}: file not found at the path from the settings: {1}", name, configured));
        }

        /// <summary>Переменные пользователя из настроек и список значений-секретов для журнала.</summary>
        internal static void ApplyUserEnvironment(ChatSettings settings, IDictionary<string, string> environment, IList<string> secrets)
        {
            foreach (var item in settings.Environment ?? new List<EnvVarSetting>())
            {
                if (string.IsNullOrWhiteSpace(item?.Name) || string.IsNullOrEmpty(item.Value))
                    continue;
                environment[item.Name.Trim()] = item.Value;
                if (item.Secret)
                    secrets.Add(item.Value);
            }
        }

        /// <summary>Убирает из окружения агента переменные приложения (по префиксам профиля): у агента не должно быть ни логина, ни секретов приложения.</summary>
        internal static void StripHostVariables(EngineBuildContext context, IDictionary<string, string> environment)
        {
            var prefixes = context.Profile?.SecretEnvironmentPrefixes ?? new string[0];
            foreach (var name in (context.HostEnvironment ?? new Dictionary<string, string>()).Keys.Where(k => prefixes.Any(p => k.StartsWith(p, StringComparison.OrdinalIgnoreCase))))
                environment[name] = null;
        }

        internal static void IsolateProfile(string home, string temp, IDictionary<string, string> environment)
        {
            environment["USERPROFILE"] = home;
            environment["HOME"] = home;
            environment["TEMP"] = temp;
            environment["TMP"] = temp;
        }

        /// <summary>Убирает из пользовательского текста конструкции шаблонизатора: он попадёт в шаблон промпта Goose.</summary>
        internal static string NeutralizeTemplate(string text) => text.Replace("{%", "{ %").Replace("{{", "{ {").Replace("{#", "{ #");
    }

    /// <summary>
    /// OpenCode (<c>opencode acp</c>). Профиль полностью изолирован: свой каталог конфигурации, данных и «домашний» каталог,
    /// агент приложения может вызывать только инструменты с префиксом имени набора (например pilot_*), выполнение кода (Code Mode) разрешено, остальное запрещено.
    /// </summary>
    public static class OpenCodeProfile
    {
        public static EngineLaunch Build(EngineBuildContext context, string executable)
        {
            var settings = context.Settings;
            var root = context.Paths.EngineRoot(EngineIds.OpenCode);
            var configDirectory = Path.Combine(root, "config", "opencode");
            var home = Path.Combine(root, "home");
            var temp = Path.Combine(root, "tmp");
            foreach (var directory in new[] { configDirectory, home, temp, Path.Combine(root, "data"), Path.Combine(root, "cache"), Path.Combine(root, "state") })
                Directory.CreateDirectory(directory);

            var config = BuildConfig(context);
            File.WriteAllText(Path.Combine(configDirectory, "opencode.jsonc"), config.ToString(Formatting.Indented), new UTF8Encoding(false));

            var environment = new Dictionary<string, string>();
            var secrets = new List<string>();
            EngineProfiles.StripHostVariables(context, environment);
            environment["XDG_CONFIG_HOME"] = Path.Combine(root, "config");
            environment["XDG_DATA_HOME"] = Path.Combine(root, "data");
            environment["XDG_CACHE_HOME"] = Path.Combine(root, "cache");
            environment["XDG_STATE_HOME"] = Path.Combine(root, "state");
            EngineProfiles.IsolateProfile(home, temp, environment);
            environment["OPENCODE_DISABLE_AUTOUPDATE"] = "1";
            environment["OPENCODE_DISABLE_CLAUDE_CODE"] = "1";
            environment["OPENCODE_DISABLE_CLAUDE_CODE_PROMPT"] = "1";
            environment["OPENCODE_DISABLE_PROJECT_CONFIG"] = "1";
            EngineProfiles.ApplyUserEnvironment(settings, environment, secrets);

            return new EngineLaunch
            {
                DisplayName = "OpenCode",
                FileName = executable,
                Arguments = new[] { "acp" }.Concat(ArgumentQuoting.Split(settings.ExtraArguments)).ToArray(),
                WorkingDirectory = context.Paths.Workspace,
                Environment = environment,
                SecretValues = secrets,
                RestrictedByUs = true,
                SystemPromptDelivered = true,
                ModelAppliedByConfig = true,
            };
        }

        /// <summary>Конфигурация OpenCode: агент приложения, права, мост к приложению, модель, наложение пользователя.</summary>
        public static JObject BuildConfig(EngineBuildContext context)
        {
            var settings = context.Settings;
            var askForWrites = settings.AskAgentPermissions;
            var server = context.Profile.ToolServerName;

            var permissions = new JArray
            {
                Permission("*", "deny"),
                Permission(server + "_*", "allow"),
            };
            foreach (var tool in context.WriteTools)
                permissions.Add(Permission(server + "_" + tool, askForWrites ? "ask" : "allow"));
            // Code Mode: модель пишет короткий скрипт, который вызывает инструменты приложения. Вложенные вызовы проверяются правилами выше.
            permissions.Add(Permission("execute", "allow"));

            var agents = new JObject
            {
                [server] = new JObject
                {
                    ["mode"] = "primary",
                    ["description"] = "Ассистент " + context.Profile.AppName,
                    ["system"] = ChatPrompts.System(context.Profile, settings.ExtraInstructions),
                    ["permissions"] = permissions,
                },
                ["build"] = new JObject { ["disabled"] = true },
                ["plan"] = new JObject { ["disabled"] = true },
                ["general"] = new JObject { ["disabled"] = true },
                ["explore"] = new JObject { ["disabled"] = true },
                ["title"] = new JObject { ["disabled"] = true },
            };

            var config = new JObject
            {
                ["$schema"] = "https://opencode.ai/config.json",
                ["update"] = "disable",
                ["snapshots"] = false,
                ["default_agent"] = server,
                ["agents"] = agents,
                ["permissions"] = new JArray(Permission("*", "deny")),
                ["mcp"] = new JObject
                {
                    ["servers"] = new JObject
                    {
                        // Сам сервер приходит от клиента в session/new; эта запись включает для него Code Mode.
                        [server] = new JObject
                        {
                            ["type"] = "local",
                            ["command"] = new JArray(context.BridgePath),
                            ["disabled"] = true,
                            ["codemode"] = true,
                            ["protocol"] = "legacy",
                        },
                    },
                },
            };

            if (!string.IsNullOrWhiteSpace(settings.ModelId))
            {
                // Вспомогательные агенты по умолчанию ходят в «малую» модель провайдера: сажаем их на выбранную.
                config["model"] = settings.ModelId.Trim();
                agents["summary"] = new JObject { ["model"] = settings.ModelId.Trim() };
                agents["compaction"] = new JObject { ["model"] = settings.ModelId.Trim() };
            }

            if (!string.IsNullOrWhiteSpace(settings.OpenCodeConfigOverride))
            {
                JObject overlay;
                try
                {
                    overlay = JObject.Parse(settings.OpenCodeConfigOverride);
                }
                catch (JsonException ex)
                {
                    throw new EngineConfigurationException(Loc.F("OpenCode configuration overlay: invalid JSON ({0})", ex.Message));
                }
                config.Merge(overlay, new JsonMergeSettings { MergeArrayHandling = MergeArrayHandling.Replace, MergeNullValueHandling = MergeNullValueHandling.Merge });
            }
            return config;
        }

        private static JObject Permission(string action, string effect) => new JObject
        {
            ["action"] = action,
            ["resource"] = "*",
            ["effect"] = effect,
        };
    }

    /// <summary>
    /// Goose (<c>goose acp</c>). Изолированный корень GOOSE_PATH_ROOT, все встроенные расширения выключены,
    /// режим approve: инструменты pilot из списка always_allow идут без вопросов, остальное спрашивает пользователя.
    /// </summary>
    public static class GooseProfile
    {
        private static readonly string[] BuiltInExtensions =
        {
            "analyze", "todo", "apps", "chatrecall", "extensionmanager", "scheduler", "summon", "summarize", "code_execution", "developer", "tom",
        };

        public static EngineLaunch Build(EngineBuildContext context, string executable)
        {
            var settings = context.Settings;
            var root = context.Paths.EngineRoot(EngineIds.Goose);
            var configDirectory = Path.Combine(root, "config");
            var promptsDirectory = Path.Combine(configDirectory, "prompts");
            var home = Path.Combine(root, "home");
            var temp = Path.Combine(root, "tmp");
            foreach (var directory in new[] { promptsDirectory, home, temp })
                Directory.CreateDirectory(directory);

            var utf8 = new UTF8Encoding(false);
            File.WriteAllText(Path.Combine(configDirectory, "config.yaml"), ConfigYaml(), utf8);
            File.WriteAllText(Path.Combine(configDirectory, "permission.yaml"), PermissionYaml(context), utf8);
            File.WriteAllText(Path.Combine(promptsDirectory, "system.md"), SystemTemplate(context.Profile, settings.ExtraInstructions), utf8);

            var environment = new Dictionary<string, string>();
            var secrets = new List<string>();
            EngineProfiles.StripHostVariables(context, environment);
            environment["GOOSE_PATH_ROOT"] = root;
            environment["GOOSE_DISABLE_KEYRING"] = "1";
            EngineProfiles.IsolateProfile(home, temp, environment);

            // Модель в виде «провайдер/модель»; без провайдера Goose возьмёт его из GOOSE_PROVIDER пользователя.
            var model = (settings.ModelId ?? "").Trim();
            if (model.Length > 0)
            {
                var slash = model.IndexOf('/');
                if (slash > 0)
                {
                    environment["GOOSE_PROVIDER"] = model.Substring(0, slash);
                    environment["GOOSE_MODEL"] = model.Substring(slash + 1);
                }
                else
                {
                    environment["GOOSE_MODEL"] = model;
                }
            }
            EngineProfiles.ApplyUserEnvironment(settings, environment, secrets);

            return new EngineLaunch
            {
                DisplayName = "Goose",
                FileName = executable,
                Arguments = new[] { "acp" }.Concat(ArgumentQuoting.Split(settings.ExtraArguments)).ToArray(),
                WorkingDirectory = context.Paths.Workspace,
                Environment = environment,
                SecretValues = secrets,
                RestrictedByUs = true,
                SystemPromptDelivered = true,
                ModelAppliedByConfig = true,
            };
        }

        public static string ConfigYaml()
        {
            var sb = new StringBuilder();
            sb.Append("GOOSE_MODE: approve\n");
            sb.Append("GOOSE_TELEMETRY_ENABLED: false\n");
            sb.Append("GOOSE_DISABLE_SESSION_NAMING: true\n");
            sb.Append("extensions:\n");
            foreach (var name in BuiltInExtensions)
            {
                sb.Append("  ").Append(name).Append(":\n");
                sb.Append("    type: platform\n");
                sb.Append("    name: ").Append(name).Append('\n');
                sb.Append("    enabled: false\n");
                sb.Append("    bundled: true\n");
            }
            return sb.ToString();
        }

        public static string PermissionYaml(EngineBuildContext context)
        {
            var askForWrites = context.Settings.AskAgentPermissions;
            var always = context.ReadTools.Concat(askForWrites ? new string[0] : context.WriteTools).ToList();
            var ask = askForWrites ? context.WriteTools.ToList() : new List<string>();

            var sb = new StringBuilder();
            sb.Append("user:\n");
            AppendList(sb, "always_allow", always, context.Profile.ToolServerName);
            AppendList(sb, "ask_before", ask, context.Profile.ToolServerName);
            sb.Append("  never_allow: []\n");
            return sb.ToString();
        }

        private static void AppendList(StringBuilder sb, string key, IList<string> tools, string server)
        {
            if (tools.Count == 0)
            {
                sb.Append("  ").Append(key).Append(": []\n");
                return;
            }
            sb.Append("  ").Append(key).Append(":\n");
            foreach (var tool in tools)
                sb.Append("  - ").Append(server).Append("__").Append(tool).Append('\n');
        }

        public static string SystemTemplate(ChatProfile profile, string extraInstructions)
        {
            var sb = new StringBuilder();
            sb.Append("{% raw %}\n");
            sb.Append(EngineProfiles.NeutralizeTemplate(ChatPrompts.System(profile, extraInstructions))).Append('\n');
            sb.Append("{% endraw %}\n");
            sb.Append("\n{% if include_extensions and not code_execution_mode %}\n");
            sb.Append("{% for extension in extensions %}\n");
            sb.Append("## {{extension.name}}\n");
            sb.Append("{% if extension.instructions %}{{extension.instructions}}{% endif %}\n");
            sb.Append("{% endfor %}\n");
            sb.Append("{% endif %}\n");
            return sb.ToString();
        }
    }

    /// <summary>
    /// Любой другой ACP-движок. Команда и окружение заданы пользователем, изоляции нет, поэтому каждый запрос разрешения
    /// движка (чтение файлов, оболочка и т.п.) показывается в окне чата, а системный промпт добавляется к первому запросу.
    /// </summary>
    public static class CustomProfile
    {
        public static EngineLaunch Build(EngineBuildContext context, string executable)
        {
            var settings = context.Settings;
            if (executable == null)
                throw new EngineConfigurationException(string.IsNullOrWhiteSpace(settings.ExecutablePath)
                    ? Loc.T("For the “Custom engine” mode, set the path to the ACP engine executable in Settings.")
                    : Loc.F("Custom engine: file not found at the path from the settings: {0}", settings.ExecutablePath));

            var environment = new Dictionary<string, string>();
            var secrets = new List<string>();
            EngineProfiles.StripHostVariables(context, environment);
            EngineProfiles.ApplyUserEnvironment(settings, environment, secrets);

            return new EngineLaunch
            {
                DisplayName = Path.GetFileNameWithoutExtension(executable),
                FileName = executable,
                Arguments = ArgumentQuoting.Split(settings.ExtraArguments),
                WorkingDirectory = context.Paths.Workspace,
                Environment = environment,
                SecretValues = secrets,
                RestrictedByUs = false,
                SystemPromptDelivered = false,
                ModelAppliedByConfig = false,
            };
        }
    }
}
