using System;
using System.Collections.Generic;

namespace NetIntelligentChat.Core.Acp
{
    /// <summary>
    /// A program that comes as a zip archive from the vendor's GitHub release. The chat downloads exactly this file and checks its SHA-256 before it
    /// unpacks the one entry it needs, so a changed or damaged download is never run.
    /// </summary>
    public sealed class EngineDownload
    {
        /// <summary>The program's version this entry was tested with.</summary>
        public string Version { get; set; }

        public string Url { get; set; }

        /// <summary>SHA-256 of the archive, 64 hexadecimal digits.</summary>
        public string Sha256 { get; set; }

        /// <summary>Path of the one file inside the archive that is unpacked.</summary>
        public string Entry { get; set; }

        /// <summary>Name the file gets in the target folder.</summary>
        public string TargetFileName { get; set; }

        /// <summary>The folder the file is unpacked into.</summary>
        public string TargetDirectory { get; set; }

        /// <summary>Size of the download, for the question shown before it starts (megabytes).</summary>
        public int Megabytes { get; set; }
    }

    /// <summary>
    /// Where the programs that are not npm packages come from. Windows only: these are the vendors' own Windows builds and installation scripts.
    /// Versions are pinned and tested: a newer build of the program is installed by the program itself or by a newer chat.
    /// </summary>
    internal static class EngineInstallSources
    {
        private static readonly Dictionary<string, EngineDownload> Archives = new Dictionary<string, EngineDownload>(StringComparer.OrdinalIgnoreCase)
        {
            // OpenCode 2 (the chat writes its configuration for version 2; the npm package opencode-ai is version 1)
            ["opencode"] = new EngineDownload
            {
                Version = "2.5.1",
                Url = "https://github.com/anomalyco/opencode/releases/download/v2.5.1/opencode-windows-x64.zip",
                Sha256 = "0072544b2a8bc9c8abbd866c7989bf41e70e8ff003b077acec8edbe63e7fe430",
                Entry = "opencode.exe",
                TargetFileName = "opencode.exe",
                Megabytes = 130,
            },
            ["goose"] = new EngineDownload
            {
                Version = "1.63.0",
                Url = "https://github.com/block/goose/releases/download/v1.63.0/goose-x86_64-pc-windows-msvc.zip",
                Sha256 = "240be9523efb0ff7464435117fe97d96858ef52731aa6b96e81c50bb61809a3f",
                Entry = "goose-package/goose.exe",
                TargetFileName = "goose.exe",
                Megabytes = 52,
            },
        };

        /// <summary>The vendors' own PowerShell installation scripts (the same one-liners their documentation gives).</summary>
        private static readonly Dictionary<string, string> Scripts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["cursor"] = "https://cursor.com/install?win32=true",
            ["junie"] = "https://junie.jetbrains.com/install.ps1",
        };

        /// <summary>The installer of uv, the Python tool Mistral Vibe is installed with.</summary>
        public const string UvScript = "https://astral.sh/uv/install.ps1";

        public static EngineDownload ArchiveOf(string engineId) =>
            engineId != null && Archives.TryGetValue(engineId, out var archive) ? Copy(archive) : null;

        public static string ScriptOf(string engineId) =>
            engineId != null && Scripts.TryGetValue(engineId, out var url) ? url : null;

        /// <summary>true: the chat knows how to install this built-in program that is not an npm package.</summary>
        public static bool Knows(string engineId) =>
            engineId != null && (Archives.ContainsKey(engineId) || Scripts.ContainsKey(engineId) || string.Equals(engineId, "vibe", StringComparison.OrdinalIgnoreCase));

        private static EngineDownload Copy(EngineDownload source) => new EngineDownload
        {
            Version = source.Version,
            Url = source.Url,
            Sha256 = source.Sha256,
            Entry = source.Entry,
            TargetFileName = source.TargetFileName,
            TargetDirectory = source.TargetDirectory,
            Megabytes = source.Megabytes,
        };
    }
}
