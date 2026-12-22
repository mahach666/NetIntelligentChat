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
            var path = Environment.GetEnvironmentVariable("PATH") ?? "";
            var added = AddedToPath(path);
            var refreshed = added.Length == 0 ? path : string.Join(Separator, new[] { path.TrimEnd(System.IO.Path.PathSeparator) }.Concat(added));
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
                PathVariable = string.Join(Separator, InstalledByChat(paths).Concat(new[] { refreshed }).Where(d => !string.IsNullOrEmpty(d))),
                RefreshedPath = added.Length == 0 ? null : refreshed,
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

        private static readonly string Separator = System.IO.Path.PathSeparator.ToString();

        /// <summary>Which engines are installed on this computer (see <see cref="EngineInventory"/>). Not for the UI thread.</summary>
        public static IReadOnlyDictionary<string, EnginePresence> Look(ChatSettings settings, ChatPaths paths, ChatProfile profile)
        {
            var context = Create(settings, paths, profile, null);
            return EngineInventory.Look(context.Catalog, settings, context.PathVariable, context.ExtraDirectories);
        }

        /// <summary>
        /// Folders that installers have added to PATH since the application started: a process keeps the PATH of its start, so without them a program
        /// installed on the advice of this very window would be found only after a restart of the application.
        /// </summary>
        private static string[] AddedToPath(string path)
        {
            try
            {
                var known = new HashSet<string>(Folders(path).Select(d => d.TrimEnd('\\')), StringComparer.OrdinalIgnoreCase);
                return new[] { EnvironmentVariableTarget.Machine, EnvironmentVariableTarget.User }
                    .SelectMany(target => Folders(Environment.GetEnvironmentVariable("PATH", target)))
                    .Where(d => known.Add(d.TrimEnd('\\'))).ToArray();
            }
            catch (System.Security.SecurityException)
            {
                return new string[0]; // the registry is closed to this process: the PATH of its start is what there is
            }
        }

        private static IEnumerable<string> Folders(string path) =>
            (path ?? "").Split(System.IO.Path.PathSeparator).Select(d => d.Trim().Trim('"')).Where(d => d.Length > 0);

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
