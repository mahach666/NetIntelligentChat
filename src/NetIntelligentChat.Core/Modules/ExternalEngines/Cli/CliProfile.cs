using System.Collections.Generic;
using System.Linq;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Rpc;
using NetIntelligentChat.Core.Settings;

namespace NetIntelligentChat.Core.Acp
{
    /// <summary>
    /// Launch profile of a catalog CLI. The program runs with the user's own profile (its sign-in and configuration live there), so there is no
    /// isolation like OpenCode and Goose get; instead every permission request of the engine (files, shell, network) goes to the user as a card
    /// in the chat window, and the system prompt is added to the first request.
    /// The application's variables with secret prefixes are removed from the engine's environment.
    /// </summary>
    public static class CliProfile
    {
        public static EngineLaunch Build(EngineBuildContext context, CliEngine engine)
        {
            var settings = context.Settings;
            var resolution = CliLauncher.Resolve(engine, settings, context.PathVariable, context.ExtraDirectories, context.Locate);
            if (resolution.Availability == CliAvailability.Missing)
                throw new EngineConfigurationException(resolution.Message);

            var environment = new Dictionary<string, string>();
            var secrets = new List<string>();
            EngineProfiles.StripHostVariables(context, environment);
            var nodeBased = !string.IsNullOrEmpty(engine.NpxPackage);
            if (nodeBased && !(context.HostEnvironment ?? new Dictionary<string, string>()).Keys.Any(k => string.Equals(k, NodeTrust.SystemCaVariable, System.StringComparison.OrdinalIgnoreCase)))
            {
                // Node.js does not look into the Windows certificate store by itself. An antivirus or a company proxy that replaces the certificates of
                // secure connections installs its own root there, and the program then fails with "self-signed certificate in certificate chain"
                // (often only on some of the connections, so a short test passes). The variable makes Node.js trust what Windows trusts (Node.js 22.19+, 24+;
                // older versions ignore it). Checking of certificates stays on. The user's own value of the variable (here or in the settings) wins.
                environment[NodeTrust.SystemCaVariable] = "1";
            }
            foreach (var pair in engine.Environment ?? new Dictionary<string, string>())
                environment[pair.Key] = pair.Value;
            EngineProfiles.ApplyUserEnvironment(settings, environment, secrets);

            var arguments = new List<string>(resolution.Arguments);
            arguments.AddRange(ArgumentQuoting.Split(settings.ExtraArguments));

            EngineLaunch consoleSignIn = null;
            if ((engine.LoginArguments != null && engine.LoginArguments.Length > 0) || engine.LoginInteractive)
            {
                // The npx part of the command line (-y package) comes before the program's own arguments; the ACP switch does not belong to a console sign-in.
                var prefix = resolution.Availability == CliAvailability.PackageRunner ? new[] { "-y", engine.NpxPackage } : new string[0];
                consoleSignIn = new EngineLaunch
                {
                    DisplayName = engine.Name,
                    FileName = resolution.FileName,
                    Arguments = prefix.Concat(engine.LoginArguments ?? new string[0]).ToArray(),
                    WorkingDirectory = context.Paths.Workspace,
                    Environment = environment,
                    SignInNote = engine.LoginNote,
                };
            }

            return new EngineLaunch
            {
                ConsoleSignIn = consoleSignIn,
                AllowedAuthMethods = engine.AuthMethods,
                DisplayName = engine.Name,
                FileName = resolution.FileName,
                Arguments = arguments.ToArray(),
                WorkingDirectory = context.Paths.Workspace,
                Environment = environment,
                NodeBased = nodeBased,
                Hosts = engine.Hosts ?? new string[0],
                SecretValues = secrets,
                RestrictedByUs = false,
                SystemPromptDelivered = false,
                ModelAppliedByConfig = false,
            };
        }
    }
}
