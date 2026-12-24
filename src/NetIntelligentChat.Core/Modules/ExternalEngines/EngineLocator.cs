using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace NetIntelligentChat.Core.Settings
{
    /// <summary>Finding an engine's executable: the explicit path from the settings, then PATH and the usual install directories.</summary>
    public static class EngineLocator
    {
        public static string[] ExecutableNames(string engineId)
        {
            switch (engineId)
            {
                // opencode2 is the name of the version 2 program where it is installed next to version 1 (the chat's configuration is for version 2)
                case EngineIds.OpenCode: return new[] { "opencode2.exe", "opencode2.cmd", "opencode2", "opencode.exe", "opencode.cmd", "opencode" };
                case EngineIds.Goose: return new[] { "goose.exe", "goose" };
                default: return new string[0];
            }
        }

        /// <param name="explicitPath">The path from the settings. If set, only it is looked at.</param>
        /// <param name="pathVariable">The value of the PATH variable.</param>
        /// <param name="extraDirectories">The usual install directories (the user profile, npm, scoop).</param>
        public static string Find(string engineId, string explicitPath, string pathVariable, IEnumerable<string> extraDirectories) =>
            FindByNames(ExecutableNames(engineId), explicitPath, pathVariable, extraDirectories);

        /// <summary>Same search for an explicit list of file names (the CLI catalog gives them for engines that have no built-in profile).</summary>
        public static string FindByNames(IEnumerable<string> executableNames, string explicitPath, string pathVariable, IEnumerable<string> extraDirectories) =>
            FindByNames(executableNames, explicitPath, pathVariable, extraDirectories, out _);

        /// <summary>
        /// The same search that passes over desktop applications: the desktop edition of a program (Qwen Code Desktop, OpenCode Desktop) installs an
        /// <c>.exe</c> with the same name, often earlier in PATH, and starting it opens a window instead of speaking ACP.
        /// <paramref name="desktopApplication"/> is the first such file that was passed over (null: none). A path given in the settings is returned as it is.
        /// </summary>
        public static string FindByNames(IEnumerable<string> executableNames, string explicitPath, string pathVariable, IEnumerable<string> extraDirectories, out string desktopApplication)
        {
            desktopApplication = null;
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
                        break; // PATH may contain directories with invalid characters
                    }
                    if (!File.Exists(candidate))
                        continue;
                    if (IsCopilotLauncher(candidate))
                        continue;
                    if (IsDesktopApplication(candidate))
                    {
                        if (desktopApplication == null)
                            desktopApplication = candidate;
                        continue;
                    }
                    return candidate;
                }
            }
            return null;
        }

        /// <summary>
        /// true: the <c>copilot</c> that VS Code puts into PATH (<c>bin\copilot-shim</c>), whether GitHub Copilot CLI is installed or not. It only looks for the
        /// program and offers to install it in a terminal; the program itself is found without it.
        /// </summary>
        private static bool IsCopilotLauncher(string path) =>
            string.Equals(Path.GetFileName(Path.GetDirectoryName(path)), "copilot-shim", StringComparison.OrdinalIgnoreCase);

        private const ushort WindowsGuiSubsystem = 2;

        /// <summary>
        /// true: <paramref name="path"/> is a Windows <c>.exe</c> of the graphical subsystem (a desktop application). Command-line agents are console programs
        /// or <c>.cmd</c> shims; a window program cannot be their ACP process. Anything that is not a readable PE file is not reported.
        /// </summary>
        public static bool IsDesktopApplication(string path)
        {
            if (string.IsNullOrEmpty(path) || !path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                return false;
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    var header = new byte[0x40];
                    if (stream.Read(header, 0, header.Length) < header.Length || header[0] != 'M' || header[1] != 'Z')
                        return false;
                    var peOffset = BitConverter.ToInt32(header, 0x3C);
                    if (peOffset < 0x40 || peOffset > 0x10000)
                        return false;
                    stream.Seek(peOffset, SeekOrigin.Begin);
                    var pe = new byte[24 + 70]; // signature, file header and the optional header up to the Subsystem field (offset 68 for PE32 and PE32+)
                    if (stream.Read(pe, 0, pe.Length) < pe.Length || pe[0] != 'P' || pe[1] != 'E' || pe[2] != 0 || pe[3] != 0)
                        return false;
                    return BitConverter.ToUInt16(pe, 24 + 68) == WindowsGuiSubsystem;
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return false;
            }
        }

        /// <summary>Directories where engines usually end up after an installation that does not edit PATH.</summary>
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
                yield return Path.Combine(localAppData, "cursor-agent"); // where the Cursor CLI installer puts cursor-agent and agent
                yield return Path.Combine(localAppData, "pnpm");
                yield return Path.Combine(localAppData, "Yarn", "bin");
                yield return Path.Combine(localAppData, "qwen-code", "bin");
                yield return Path.Combine(localAppData, "Programs", "OpenAI", "Codex", "bin");
                yield return Path.Combine(localAppData, productId, "engines", "bin");
                // CLIs installed by the chat itself (EngineInstaller): npm puts the shims into the prefix folder on Windows and into bin elsewhere.
                yield return Path.Combine(localAppData, productId, "engines", "npm");
                yield return Path.Combine(localAppData, productId, "engines", "npm", "bin");
            }
        }
    }
}
