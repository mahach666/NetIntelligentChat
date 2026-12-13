using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NetIntelligentChat.Core.Localization;
using NetIntelligentChat.Core.Settings;

namespace NetIntelligentChat.Core.Acp
{
    /// <summary>How a catalog CLI would be started right now.</summary>
    public enum CliAvailability
    {
        /// <summary>The program was found (explicit path, PATH or a well-known folder).</summary>
        Installed,

        /// <summary>Not installed, but the user allowed package runners and npx is available: the program would be downloaded and run through npx.</summary>
        PackageRunner,

        /// <summary>Cannot be started: <see cref="CliResolution.Message"/> says what to do.</summary>
        Missing,
    }

    /// <summary>Result of looking for a catalog CLI.</summary>
    public sealed class CliResolution
    {
        public CliAvailability Availability { get; set; }

        /// <summary>The program to start (the CLI itself or npx); null when <see cref="Availability"/> is <see cref="CliAvailability.Missing"/>.</summary>
        public string FileName { get; set; }

        /// <summary>Arguments before the user's extra arguments: the package for npx and the ACP switch.</summary>
        public string[] Arguments { get; set; } = new string[0];

        /// <summary>Where the program was found, or what is missing and how to fix it, with the install hint (for a conversation that cannot start).</summary>
        public string Message { get; set; }

        /// <summary>The same without the install hint, for a settings page that shows the hint in its own guide.</summary>
        public string Summary { get; set; }
    }

    /// <summary>Finds a catalog CLI and builds its command line. Pure file-system lookups, no process is started.</summary>
    public static class CliLauncher
    {
        private static readonly string[] NpxNames = { "npx.cmd", "npx.exe", "npx" };

        public static CliResolution Resolve(
            CliEngine engine,
            ChatSettings settings,
            string pathVariable,
            IEnumerable<string> extraDirectories,
            Func<string, string, string> locate = null)
        {
            var explicitPath = settings.ExecutablePath;
            string desktopApplication = null;
            var found = locate != null
                ? locate(engine.Id, explicitPath)
                : EngineLocator.FindByNames(engine.Executables, explicitPath, pathVariable, extraDirectories, out desktopApplication);
            if (found != null && !string.IsNullOrWhiteSpace(explicitPath) && EngineLocator.IsDesktopApplication(found))
            {
                var message = Loc.F("{0}: the path from the settings points to a desktop application, not the command-line program: {1}. Clear the path or point it to the command-line program.", engine.Name, found);
                return new CliResolution { Availability = CliAvailability.Missing, Message = message, Summary = message };
            }
            if (found != null)
            {
                return new CliResolution
                {
                    Availability = CliAvailability.Installed,
                    FileName = found,
                    Arguments = engine.Arguments ?? new string[0],
                    Message = Loc.F("Found: {0}", found),
                    Summary = Loc.F("Found: {0}", found),
                };
            }

            if (!string.IsNullOrWhiteSpace(explicitPath))
            {
                return new CliResolution
                {
                    Availability = CliAvailability.Missing,
                    Message = Loc.F("{0}: file not found at the path from the settings: {1}", engine.Name, explicitPath),
                    Summary = Loc.F("{0}: file not found at the path from the settings: {1}", engine.Name, explicitPath),
                };
            }

            var install = string.IsNullOrWhiteSpace(engine.InstallHint) ? "" : " " + EndSentence(Loc.T(engine.InstallHint));
            var notFound = desktopApplication == null
                ? Loc.F("{0} was not found in PATH or the usual install folders.", engine.Name)
                : Loc.F("{0}: only a desktop application was found ({1}), not the command-line program.", engine.Name, desktopApplication);
            if (string.IsNullOrWhiteSpace(engine.NpxPackage))
            {
                return new CliResolution
                {
                    Availability = CliAvailability.Missing,
                    Message = notFound + install,
                    Summary = notFound,
                };
            }

            if (!settings.AllowPackageRunners)
            {
                var allowRunners = Loc.T("Or allow package runners in the settings: the chat then starts it with npx and downloads it from the npm registry.");
                return new CliResolution
                {
                    Availability = CliAvailability.Missing,
                    Message = notFound + install + " " + allowRunners,
                    Summary = notFound + " " + allowRunners,
                };
            }

            var npx = locate != null ? locate("npx", null) : EngineLocator.FindByNames(NpxNames, null, pathVariable, extraDirectories);
            if (npx == null)
            {
                return new CliResolution
                {
                    Availability = CliAvailability.Missing,
                    Message = Loc.F("{0} was not found, and npx (Node.js) is not installed, so it cannot be downloaded.", engine.Name) + install,
                    Summary = Loc.F("{0} was not found, and npx (Node.js) is not installed, so it cannot be downloaded.", engine.Name),
                };
            }

            return new CliResolution
            {
                Availability = CliAvailability.PackageRunner,
                FileName = npx,
                Arguments = new[] { "-y", engine.NpxPackage }.Concat(engine.Arguments ?? new string[0]).ToArray(),
                Message = Loc.F("Not installed: it will be started with npx (package {0}, downloaded from the npm registry).", engine.NpxPackage),
                Summary = Loc.F("Not installed: it will be started with npx (package {0}, downloaded from the npm registry).", engine.NpxPackage),
            };
        }

        /// <summary>A hint is a phrase without a full stop; another sentence follows it, so it gets one.</summary>
        private static string EndSentence(string text)
        {
            var trimmed = text.TrimEnd();
            return trimmed.Length == 0 || ".!?。".IndexOf(trimmed[trimmed.Length - 1]) >= 0 ? trimmed : trimmed + ".";
        }
    }
}
