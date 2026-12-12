using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace NetIntelligentChat.Core.Settings
{
    /// <summary>Поиск исполняемого файла движка: явный путь из настроек, затем PATH и привычные каталоги установки.</summary>
    public static class EngineLocator
    {
        public static string[] ExecutableNames(string engineId)
        {
            switch (engineId)
            {
                case EngineIds.OpenCode: return new[] { "opencode.exe", "opencode.cmd", "opencode" };
                case EngineIds.Goose: return new[] { "goose.exe", "goose" };
                default: return new string[0];
            }
        }

        /// <param name="explicitPath">Путь из настроек. Если задан, ищем только его.</param>
        /// <param name="pathVariable">Значение переменной PATH.</param>
        /// <param name="extraDirectories">Привычные каталоги установки (профиль пользователя, npm, scoop).</param>
        public static string Find(string engineId, string explicitPath, string pathVariable, IEnumerable<string> extraDirectories) =>
            FindByNames(ExecutableNames(engineId), explicitPath, pathVariable, extraDirectories);

        /// <summary>Same search for an explicit list of file names (the CLI catalog gives them for engines that have no built-in profile).</summary>
        public static string FindByNames(IEnumerable<string> executableNames, string explicitPath, string pathVariable, IEnumerable<string> extraDirectories)
        {
            if (!string.IsNullOrWhiteSpace(explicitPath))
                return File.Exists(explicitPath) ? explicitPath : null;

            var names = (executableNames ?? Enumerable.Empty<string>()).ToArray();
            var directories = (pathVariable ?? "").Split(Path.PathSeparator)
                .Concat(extraDirectories ?? Enumerable.Empty<string>())
                .Select(d => d.Trim().Trim('"'))
                .Where(d => d.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase);

            foreach (var directory in directories)
            {
                foreach (var name in names)
                {
                    string candidate;
                    try
                    {
                        candidate = Path.Combine(directory, name);
                    }
                    catch (ArgumentException)
                    {
                        break; // в PATH встречаются каталоги с недопустимыми символами
                    }
                    if (File.Exists(candidate))
                        return candidate;
                }
            }
            return null;
        }

        /// <summary>Каталоги, где движки обычно оказываются после установки без правки PATH.</summary>
        public static IEnumerable<string> WellKnownDirectories(string userProfile, string appData, string localAppData, string productId = "NetIntelligentChat")
        {
            if (!string.IsNullOrEmpty(userProfile))
            {
                yield return Path.Combine(userProfile, ".opencode", "bin");
                yield return Path.Combine(userProfile, ".local", "bin");
                yield return Path.Combine(userProfile, "scoop", "shims");
                yield return Path.Combine(userProfile, ".bun", "bin");
                yield return Path.Combine(userProfile, ".cargo", "bin");
                yield return Path.Combine(userProfile, ".volta", "bin");
            }
            if (!string.IsNullOrEmpty(appData))
                yield return Path.Combine(appData, "npm");
            if (!string.IsNullOrEmpty(localAppData))
            {
                yield return Path.Combine(localAppData, "Programs", "opencode");
                yield return Path.Combine(localAppData, "Programs", "goose");
                yield return Path.Combine(localAppData, "Microsoft", "WinGet", "Links");
                yield return Path.Combine(localAppData, "pnpm");
                yield return Path.Combine(localAppData, productId, "engines", "bin");
            }
        }
    }
}
