using System.Collections.Generic;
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
            foreach (var pair in engine.Environment ?? new Dictionary<string, string>())
                environment[pair.Key] = pair.Value;
            EngineProfiles.ApplyUserEnvironment(settings, environment, secrets);

            var arguments = new List<string>(resolution.Arguments);
            arguments.AddRange(ArgumentQuoting.Split(settings.ExtraArguments));

            return new EngineLaunch
            {
                DisplayName = engine.Name,
                FileName = resolution.FileName,
                Arguments = arguments.ToArray(),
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
