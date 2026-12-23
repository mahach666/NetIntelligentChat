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
    /// <summary>Everything needed to assemble an engine launch.</summary>
    public sealed class EngineBuildContext
    {
        public ChatSettings Settings { get; set; }
        public ChatPaths Paths { get; set; }

        /// <summary>The host application: the tool set name for the engine, environment variables not given to the engine, the prompt texts.</summary>
        public ChatProfile Profile { get; set; } = new ChatProfile();

        /// <summary>The executable of the bridge to the application (nic-bridge.exe).</summary>
        public string BridgePath { get; set; }

        public IReadOnlyList<string> ReadTools { get; set; } = new string[0];
        public IReadOnlyList<string> WriteTools { get; set; } = new string[0];

        /// <summary>The application process's environment: variables with the prefixes from <see cref="ChatProfile.SecretEnvironmentPrefixes"/> do not reach the agent's environment.</summary>
        public IDictionary<string, string> HostEnvironment { get; set; } = new Dictionary<string, string>();

        public string PathVariable { get; set; }

        /// <summary>
        /// PATH for a catalog program when the application's own one is out of date (a program or Node.js was installed after the application had started).
        /// Null: the program inherits the application's PATH.
        /// </summary>
        public string RefreshedPath { get; set; }
        public IEnumerable<string> ExtraDirectories { get; set; } = new string[0];

        /// <summary>For tests: replaces the executable lookup.</summary>
        public Func<string, string, string> Locate { get; set; }

        /// <summary>Agent CLIs that can be selected besides OpenCode and Goose (built-in list plus the user's <c>engines.json</c>). Null: the built-in list.</summary>
        public IReadOnlyList<CliEngine> Catalog { get; set; }
    }

    /// <summary>Builds the launch of the built-in engine profiles: OpenCode, Goose and a "custom" ACP engine.</summary>
    public static class EngineProfiles
    {
        // codex-acp skips a forwarded server if its name already exists in the user's Codex config.
        internal static string BridgeServerName(string engineId, string serverName) =>
            string.Equals(engineId, "codex", StringComparison.OrdinalIgnoreCase) ? "nic_" + serverName : serverName;

        public static EngineLaunch Build(EngineBuildContext context)
        {
            var settings = context.Settings ?? new ChatSettings();
            string desktopApplication = null;
            var executable = (context.Locate ?? ((id, explicitPath) => EngineLocator.FindByNames(
                EngineLocator.ExecutableNames(id), explicitPath, context.PathVariable, context.ExtraDirectories, out desktopApplication)))
                (settings.EngineId, settings.ExecutablePath);
            switch (settings.EngineId)
            {
                case EngineIds.OpenCode:
                    return OpenCodeProfile.Build(context, Require(executable, "OpenCode", settings.ExecutablePath, desktopApplication));
                case EngineIds.Goose:
                    return GooseProfile.Build(context, Require(executable, "Goose", settings.ExecutablePath, desktopApplication));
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

        internal static string Require(string path, string name, string configured, string desktopApplication = null)
        {
            if (path != null && !string.IsNullOrWhiteSpace(configured) && EngineLocator.IsDesktopApplication(path))
                throw new EngineConfigurationException(Loc.F("{0}: the path from the settings points to a desktop application, not the command-line program: {1}. Clear the path or point it to the command-line program.", name, path));
            if (path != null)
                return path;
            if (desktopApplication != null)
                throw new EngineConfigurationException((Loc.F("{0}: only a desktop application was found ({1}), not the command-line program.", name, desktopApplication) + " " + InstallLine(name)).TrimEnd());
            throw new EngineConfigurationException(string.IsNullOrWhiteSpace(configured)
                ? (Loc.F("{0} was not found in PATH or the usual install folders. Install the engine and set its path in the chat settings.", name) + " " + InstallLine(name)).TrimEnd()
                : Loc.F("{0}: file not found at the path from the settings: {1}", name, configured));
        }

        private static string InstallLine(string name) =>
            name == "OpenCode" ? Loc.T("OpenCode 2 is needed (the chat writes its configuration for version 2): download the Windows build from opencode.ai/v2/docs. The npm package opencode-ai is version 1.") : "";

        /// <summary>The user's variables from the settings and the list of secret values for the log.</summary>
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

        /// <summary>Removes the application's variables (by the profile's prefixes) from the agent's environment: the agent must have neither the application's login nor its secrets.</summary>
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

        /// <summary>Removes template engine constructs from the user's text: it will land in the Goose prompt template.</summary>
        internal static string NeutralizeTemplate(string text) => text.Replace("{%", "{ %").Replace("{{", "{ {").Replace("{#", "{ #");
    }

    /// <summary>
    /// OpenCode (<c>opencode acp</c>). The profile is fully isolated: its own configuration, data and "home" directories,
    /// the application's agent may call only the tools with the tool set name prefix (for example pilot_*), code execution (Code Mode) is allowed, everything else is forbidden.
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

        /// <summary>The OpenCode configuration: the application's agent, permissions, the bridge to the application, the model, the user's overlay.</summary>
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
            // An extra JS layer can evaluate the host's async function without ever invoking the MCP tool.
            var useOpenCodeRuntime = !context.Profile.ProvidesExternalCodeMode;
            if (useOpenCodeRuntime)
                permissions.Add(Permission("execute", "allow"));

            var agents = new JObject
            {
                [server] = new JObject
                {
                    ["mode"] = "primary",
                    ["description"] = "Assistant in " + context.Profile.AppName,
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
                        // The server itself comes from the client in session/new; select the script runtime once.
                        [server] = new JObject
                        {
                            ["type"] = "local",
                            ["command"] = new JArray(context.BridgePath),
                            ["disabled"] = true,
                            ["codemode"] = useOpenCodeRuntime,
                            ["protocol"] = "legacy",
                        },
                    },
                },
            };

            if (!string.IsNullOrWhiteSpace(settings.ModelId))
            {
                // Helper agents go to the provider's "small" model by default: put them on the selected one.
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
    /// Goose (<c>goose acp</c>). An isolated GOOSE_PATH_ROOT, all built-in extensions are off,
    /// approve mode: the pilot tools from the always_allow list go without asking, the rest is asked from the user.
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

            // The model as "provider/model"; without a provider Goose takes it from the user's GOOSE_PROVIDER.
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
                SessionModelIdsDiffer = true,
            };
        }

        /// <summary>
        /// The provider the model of Goose is looked for with: the part before the first "/" of the typed model, else GOOSE_PROVIDER from the variables of the
        /// program in the settings, else from the computer (<paramref name="hostVariable"/>). Empty when there is none.
        /// </summary>
        public static string ProviderOf(ChatSettings settings, Func<string, string> hostVariable)
        {
            var model = (settings?.ModelId ?? "").Trim();
            var slash = model.IndexOf('/');
            if (slash > 0)
                return model.Substring(0, slash).Trim();
            var typed = (settings?.Environment ?? new List<EnvVarSetting>())
                .LastOrDefault(e => e != null && string.Equals((e.Name ?? "").Trim(), "GOOSE_PROVIDER", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(e.Value));
            if (typed != null)
                return typed.Value.Trim();
            return (hostVariable?.Invoke("GOOSE_PROVIDER") ?? "").Trim();
        }

        /// <summary>
        /// Goose names the models of the provider it was started with without the provider ("gpt-4o-mini"), while the chat takes the model as
        /// "provider/model" (the part before the first "/" is the provider, the rest is the model, which may itself contain "/"). The list of the settings
        /// window therefore offers "provider/model", so a chosen entry works as it stands. Without a provider the list is returned unchanged.
        /// </summary>
        public static AcpModelChoice[] QualifyModels(IEnumerable<AcpModelChoice> models, string provider)
        {
            var list = (models ?? new AcpModelChoice[0]).Where(m => m != null && !string.IsNullOrWhiteSpace(m.Id)).ToArray();
            provider = (provider ?? "").Trim();
            if (provider.Length == 0)
                return list;
            // Always, even when the model's own name starts with the provider's ("openrouter/auto" of OpenRouter): Goose gave bare names in the live check.
            return list.Select(m => new AcpModelChoice { Id = provider + "/" + m.Id, Name = string.IsNullOrWhiteSpace(m.Name) ? m.Id : m.Name }).ToArray();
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
    /// Any other ACP engine. The command and environment are set by the user, there is no isolation, so every permission request
    /// of the engine (reading files, the shell and so on) is shown in the chat window, and the system prompt is added to the first request.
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
