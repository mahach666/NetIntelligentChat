using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NetIntelligentChat.Core.Acp;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Settings;
using NetIntelligentChat.Core.Rpc;

namespace NetIntelligentChat.Wpf.Modules
{
    /// <summary>Builds the launch description of an external engine from the process environment. Shared by the chat and by the settings window's Check and Sign in buttons.</summary>
    internal static class EngineContexts
    {
        public static EngineBuildContext Create(
            ChatSettings settings, ChatPaths paths, ChatProfile profile, string bridgePath,
            IEnumerable<string> readTools = null, IEnumerable<string> writeTools = null)
        {
            var environment = Environment.GetEnvironmentVariables().Cast<DictionaryEntry>()
                .GroupBy(e => (string)e.Key, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => (string)g.First().Value, StringComparer.OrdinalIgnoreCase);
            return new EngineBuildContext
            {
                Settings = settings,
                Paths = paths,
                Profile = profile,
                BridgePath = bridgePath,
                ReadTools = (readTools ?? new string[0]).ToArray(),
                WriteTools = (writeTools ?? new string[0]).ToArray(),
                HostEnvironment = environment,
                // what the Install button put into the chat's own folder comes first: the person pressed it to get exactly that program, even when another copy is installed globally
                PathVariable = string.Join(System.IO.Path.PathSeparator.ToString(), InstalledByChat(paths).Concat(new[] { Environment.GetEnvironmentVariable("PATH") }).Where(d => !string.IsNullOrEmpty(d))),
                ExtraDirectories = EngineLocator.WellKnownDirectories(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    profile.ProductId)
                    .Concat(InstalledByChat(paths))
                    .ToArray(),
                Catalog = CliCatalog.Current,
            };
        }

        /// <summary>Where the "Install" button puts npm packages and unpacked programs: in the chat's own data folder, wherever the host keeps it.</summary>
        private static IEnumerable<string> InstalledByChat(ChatPaths paths)
        {
            if (paths == null)
                yield break;
            var prefix = EngineInstaller.PrefixOf(paths);
            yield return prefix;
            yield return System.IO.Path.Combine(prefix, "bin");
            yield return EngineInstaller.ProgramsOf(paths);
        }
    }
}
