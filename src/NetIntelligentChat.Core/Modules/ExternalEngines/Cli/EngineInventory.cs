using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NetIntelligentChat.Core.Settings;

namespace NetIntelligentChat.Core.Acp
{
    /// <summary>Whether an engine's program is on this computer.</summary>
    public enum EnginePresence
    {
        Missing,

        /// <summary>The program itself is there, but the chat talks to it through an adapter that is not (<see cref="CliEngine.BaseExecutables"/>).</summary>
        NeedsAdapter,

        Installed,
    }

    /// <summary>
    /// Looks which engines are installed on this computer. Only files are looked at: nothing is started, no configuration or sign-in of a program is read.
    /// A PATH with network folders can make it slow, so call it off the UI thread.
    /// </summary>
    public static class EngineInventory
    {
        public static IReadOnlyDictionary<string, EnginePresence> Look(IEnumerable<CliEngine> catalog, ChatSettings settings, string pathVariable, IEnumerable<string> extraDirectories)
        {
            // Every folder is asked about dozens of names: folders that do not exist are left out once.
            var folders = (pathVariable ?? "").Split(Path.PathSeparator)
                .Concat(extraDirectories ?? new string[0])
                .Select(d => d.Trim().Trim('"'))
                .Where(d => d.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(Directory.Exists)
                .ToArray();
            bool Has(IEnumerable<string> names, string explicitPath) => EngineLocator.FindByNames(names, explicitPath, null, folders) != null;

            var result = new Dictionary<string, EnginePresence>(StringComparer.Ordinal);
            foreach (var id in new[] { EngineIds.OpenCode, EngineIds.Goose })
                result[id] = Has(EngineLocator.ExecutableNames(id), PathOf(settings, id)) ? EnginePresence.Installed : EnginePresence.Missing;
            foreach (var engine in catalog ?? new CliEngine[0])
            {
                result[engine.Id] = Has(engine.Executables, PathOf(settings, engine.Id)) ? EnginePresence.Installed
                    : Has(engine.BaseExecutables, null) ? EnginePresence.NeedsAdapter
                    : EnginePresence.Missing;
            }
            return result;
        }

        /// <summary>The path the user has set for the engine: the flat field belongs to the selected engine, the others are remembered in the map.</summary>
        private static string PathOf(ChatSettings settings, string id) =>
            settings == null ? null : settings.EngineId == id ? settings.ExecutablePath : settings.EngineValues(id).ExecutablePath;
    }
}
