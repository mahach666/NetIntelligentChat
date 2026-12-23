using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NetIntelligentChat.Core.Localization;
using NetIntelligentChat.Core.Rpc;
using NetIntelligentChat.Core.Settings;

namespace NetIntelligentChat.Core.Acp
{
    /// <summary>What "Install" would do for a program: run a command (npm, the vendor's installation script, uv) or download and unpack an archive. Shown to the user before anything starts.</summary>
    public sealed class EngineInstallPlan
    {
        public bool Allowed { get; set; }

        /// <summary>Why it cannot be done (the program is not one the chat knows how to install, Node.js is not installed).</summary>
        public string Reason { get; set; }

        public string FileName { get; set; }
        public string[] Arguments { get; set; } = new string[0];

        /// <summary>Name shown for the program when it is found only after the first step has run (uv, installed by <see cref="Before"/>).</summary>
        public string ProgramName { get; set; }

        /// <summary>Looks the program up after <see cref="Before"/> has run, when <see cref="FileName"/> was not known yet.</summary>
        public Func<string> ResolveFileName { get; set; }

        /// <summary>A step that runs first (installs uv for Mistral Vibe). If it fails, nothing else runs.</summary>
        public EngineInstallPlan Before { get; set; }

        /// <summary>Not null: the plan downloads this archive and unpacks one file instead of running <see cref="FileName"/>.</summary>
        public EngineDownload Download { get; set; }

        /// <summary>The working folder: the private npm prefix, or the chat's engines folder for downloads and scripts.</summary>
        public string Prefix { get; set; }

        /// <summary>Where the program ends up, as text for the question shown before the installation.</summary>
        public string Destination { get; set; }

        /// <summary>Everything that will happen, one line per step: the commands and the download.</summary>
        public string CommandLine
        {
            get
            {
                var lines = new List<string>();
                if (Before != null)
                    lines.Add(Before.CommandLine);
                if (Download != null)
                    lines.Add(Loc.F("Download {0} (about {1} MB), check its checksum and unpack {2}.", Download.Url, Download.Megabytes, Download.TargetFileName));
                else
                    lines.Add(((FileName == null ? ProgramName : Path.GetFileName(FileName)) is string name && name.Length > 0 ? name + " " : "") + ArgumentQuoting.Join(Arguments));
                return string.Join("\n", lines);
            }
        }
    }

    public sealed class EngineInstallResult
    {
        public bool Succeeded { get; set; }

        /// <summary>The last lines of what npm printed (the reason when it failed).</summary>
        public string Output { get; set; }
    }

    /// <summary>
    /// Installs an agent program for the current user, without administrator rights: npm packages with <c>npm install -g --prefix</c> into the chat's
    /// data folder; OpenCode 2 and Goose from the vendors' release archives (checksum checked) into the chat's <c>engines\bin</c> folder; Cursor, Junie
    /// and Mistral Vibe with the vendors' own installation commands. The folders the chat installs into are on the search path of
    /// <see cref="EngineLocator"/>, so the program is found without editing PATH.
    /// </summary>
    public static class EngineInstaller
    {
        public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(6);

        private static readonly string[] NpmNames = { "npm.cmd", "npm.exe", "npm" };
        private static readonly string[] UvNames = { "uv.exe", "uv" };

        /// <summary>The folder npm CLIs are installed into.</summary>
        public static string PrefixOf(ChatPaths paths) => Path.Combine(paths.Root, "engines", "npm");

        /// <summary>The folder programs unpacked from archives are put into.</summary>
        public static string ProgramsOf(ChatPaths paths) => Path.Combine(paths.Root, "engines", "bin");

        private static string WorkFolderOf(ChatPaths paths) => Path.Combine(paths.Root, "engines");

        private static bool IsWindows => Path.DirectorySeparatorChar == '\\';

        /// <summary>true: the Install button has something to offer for this catalog program (an npm package or a program the chat knows how to install).</summary>
        public static bool CanInstall(CliEngine engine) =>
            engine != null && (!string.IsNullOrWhiteSpace(engine.NpxPackage) || (!engine.FromUser && EngineInstallSources.Knows(engine.Id)));

        /// <summary>The same for OpenCode and Goose, which are not in the catalog.</summary>
        public static bool CanInstall(string engineId) => EngineInstallSources.Knows(engineId);

        public static EngineInstallPlan Plan(CliEngine engine, ChatPaths paths, string pathVariable, IEnumerable<string> extraDirectories, bool? windows = null)
        {
            if (string.IsNullOrWhiteSpace(engine.NpxPackage))
            {
                if (!engine.FromUser && EngineInstallSources.Knows(engine.Id))
                    return PlanProgram(engine.Id, engine.Name, paths, pathVariable, extraDirectories, windows);

                var unknown = new EngineInstallPlan { Prefix = PrefixOf(paths) };
                unknown.Reason = string.IsNullOrWhiteSpace(engine.InstallHint)
                    ? Loc.F("{0} is not an npm package, so the chat cannot install it.", engine.Name)
                    : Loc.F("{0} is not an npm package, so the chat cannot install it.", engine.Name) + " " + Loc.T(engine.InstallHint);
                return unknown;
            }

            var plan = new EngineInstallPlan { Prefix = PrefixOf(paths) };
            var npm = EngineLocator.FindByNames(NpmNames, null, pathVariable, extraDirectories);
            if (npm == null)
            {
                plan.Reason = Loc.T("Node.js (npm) is not installed. Install Node.js LTS from nodejs.org, then press Install again.");
                return plan;
            }

            plan.FileName = npm;
            plan.Arguments = new[] { "install", "-g", "--prefix", plan.Prefix, engine.NpxPackage, "--no-audit", "--no-fund", "--loglevel=error" };
            plan.Destination = plan.Prefix;
            plan.Allowed = true;
            return plan;
        }

        /// <summary>The plan for a program that is not an npm package: OpenCode 2 and Goose (archives), Cursor and Junie (installation scripts), Mistral Vibe (uv).</summary>
        public static EngineInstallPlan PlanProgram(string engineId, string name, ChatPaths paths, string pathVariable, IEnumerable<string> extraDirectories, bool? windows = null)
        {
            var plan = new EngineInstallPlan { Prefix = WorkFolderOf(paths) };
            if (!EngineInstallSources.Knows(engineId))
            {
                plan.Reason = Loc.F("{0} is not an npm package, so the chat cannot install it.", name);
                return plan;
            }
            if (!(windows ?? IsWindows))
            {
                plan.Reason = Loc.F("The chat installs {0} on Windows only.", name);
                return plan;
            }

            var directories = (extraDirectories ?? new string[0]).ToArray();
            var archive = EngineInstallSources.ArchiveOf(engineId);
            if (archive != null)
            {
                archive.TargetDirectory = ProgramsOf(paths);
                plan.Download = archive;
                plan.Destination = archive.TargetDirectory;
                plan.Allowed = true;
                return plan;
            }

            var userFolders = Loc.T("the folders the vendor's installer uses inside your user profile (no administrator rights are needed)");
            var script = EngineInstallSources.ScriptOf(engineId);
            if (script != null)
            {
                var run = ScriptPlan(script, plan.Prefix);
                run.Destination = userFolders;
                return run;
            }

            // Mistral Vibe: uv installs it; uv itself is installed first when it is missing
            string FindUv() => EngineLocator.FindByNames(UvNames, null, pathVariable, directories);
            var uv = FindUv();
            plan.ProgramName = "uv";
            plan.FileName = uv;
            plan.ResolveFileName = FindUv;
            plan.Arguments = new[] { "tool", "install", "--python", "3.14", "mistral-vibe" };
            plan.Destination = userFolders;
            if (uv == null)
                plan.Before = ScriptPlan(EngineInstallSources.UvScript, plan.Prefix);
            plan.Allowed = true;
            return plan;
        }

        private static EngineInstallPlan ScriptPlan(string url, string workFolder) => new EngineInstallPlan
        {
            Allowed = true,
            Prefix = workFolder,
            FileName = "powershell.exe",
            Arguments = new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", "irm '" + url + "' | iex" },
        };

        public static async Task<EngineInstallResult> RunAsync(EngineInstallPlan plan, TimeSpan timeout, CancellationToken cancellation, HttpClient http = null)
        {
            if (!plan.Allowed)
                throw new InvalidOperationException(plan.Reason);

            Directory.CreateDirectory(plan.Prefix);
            if (plan.Before != null)
            {
                var first = await RunAsync(plan.Before, timeout, cancellation, http).ConfigureAwait(false);
                if (!first.Succeeded)
                    return first;
            }

            if (plan.Download != null)
                return await DownloadAsync(plan, timeout, cancellation, http).ConfigureAwait(false);
            return await RunProcessAsync(plan, timeout, cancellation).ConfigureAwait(false);
        }

        // ---- archive ----

        private static bool IsAllowedUrl(string url) =>
            Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback));

        private static string Hex(byte[] bytes) => string.Concat(bytes.Select(b => b.ToString("x2")));

        private static EngineInstallResult Failed(string text) => new EngineInstallResult { Succeeded = false, Output = text };

        private static async Task<EngineInstallResult> DownloadAsync(EngineInstallPlan plan, TimeSpan timeout, CancellationToken cancellation, HttpClient http)
        {
            var download = plan.Download;
            if (!IsAllowedUrl(download.Url))
                return Failed(Loc.F("The download failed: {0}", download.Url));

            var ownClient = http == null;
            var client = http ?? new HttpClient { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
            var archiveFile = Path.Combine(plan.Prefix, "download-" + Guid.NewGuid().ToString("N") + ".zip");
            var targetFile = Path.Combine(download.TargetDirectory, download.TargetFileName);
            var newFile = targetFile + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".new";
            try
            {
                using (var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
                {
                    limit.CancelAfter(timeout);
                    try
                    {
                        string actual;
                        using (var response = await client.GetAsync(download.Url, HttpCompletionOption.ResponseHeadersRead, limit.Token).ConfigureAwait(false))
                        {
                            if (!response.IsSuccessStatusCode)
                                return Failed(Loc.F("The download failed: the server answered {0}.", (int)response.StatusCode));
                            using (var input = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                            using (var output = new FileStream(archiveFile, FileMode.Create, FileAccess.Write, FileShare.None))
                            using (var sha = SHA256.Create())
                            {
                                var buffer = new byte[81920];
                                int read;
                                while ((read = await input.ReadAsync(buffer, 0, buffer.Length, limit.Token).ConfigureAwait(false)) > 0)
                                {
                                    sha.TransformBlock(buffer, 0, read, null, 0);
                                    await output.WriteAsync(buffer, 0, read, limit.Token).ConfigureAwait(false);
                                }
                                sha.TransformFinalBlock(new byte[0], 0, 0);
                                actual = Hex(sha.Hash);
                            }
                        }

                        if (!string.Equals(actual, download.Sha256, StringComparison.OrdinalIgnoreCase))
                            return Failed(Loc.T("The downloaded file does not match the checksum the chat expects, so it was not used. Nothing was installed."));

                        Directory.CreateDirectory(download.TargetDirectory);
                        using (var archive = new ZipArchive(new FileStream(archiveFile, FileMode.Open, FileAccess.Read, FileShare.Read), ZipArchiveMode.Read))
                        {
                            var entry = archive.Entries.FirstOrDefault(e => string.Equals(e.FullName, download.Entry, StringComparison.OrdinalIgnoreCase));
                            if (entry == null)
                                return Failed(Loc.F("The archive does not contain {0}.", download.Entry));
                            using (var from = entry.Open())
                            using (var to = new FileStream(newFile, FileMode.Create, FileAccess.Write, FileShare.None))
                                await from.CopyToAsync(to, 81920, limit.Token).ConfigureAwait(false);
                        }

                        try
                        {
                            if (File.Exists(targetFile))
                                File.Delete(targetFile);
                            File.Move(newFile, targetFile);
                        }
                        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                        {
                            return Failed(Loc.F("Could not replace {0}: close the program if it is running and press Install again.", targetFile));
                        }

                        return new EngineInstallResult { Succeeded = true, Output = targetFile };
                    }
                    catch (OperationCanceledException)
                    {
                        if (cancellation.IsCancellationRequested)
                            throw;
                        return Failed(Loc.F("The installation did not finish in {0} minutes.", (int)timeout.TotalMinutes));
                    }
                    catch (HttpRequestException ex)
                    {
                        return Failed(Loc.F("The download failed: {0}", ex.InnerException?.Message ?? ex.Message));
                    }
                    catch (InvalidDataException)
                    {
                        return Failed(Loc.T("The downloaded file is not a valid archive. Nothing was installed."));
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                    {
                        return Failed(Loc.F("The installation failed: {0}", ex.Message));
                    }
                }
            }
            finally
            {
                if (ownClient)
                    client.Dispose();
                foreach (var file in new[] { archiveFile, newFile })
                {
                    try
                    {
                        if (File.Exists(file))
                            File.Delete(file);
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                    {
                        // a leftover temporary file does no harm
                    }
                }
            }
        }

        // ---- command ----

        private static async Task<EngineInstallResult> RunProcessAsync(EngineInstallPlan plan, TimeSpan timeout, CancellationToken cancellation)
        {
            var fileName = plan.FileName ?? plan.ResolveFileName?.Invoke();
            if (fileName == null)
                return Failed(Loc.F("{0} was not found after it was installed. Close the chat, open it again and press Install again.", plan.ProgramName ?? "The program"));
            var arguments = ArgumentQuoting.Join(plan.Arguments);
            var extension = Path.GetExtension(fileName)?.ToLowerInvariant();
            if (extension == ".cmd" || extension == ".bat")
            {
                arguments = "/d /s /c \"" + ArgumentQuoting.Join(new[] { fileName }.Concat(plan.Arguments)) + "\"";
                fileName = System.Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
            }

            var info = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                WorkingDirectory = plan.Prefix,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
            };
            info.EnvironmentVariables["npm_config_update_notifier"] = "false";
            info.EnvironmentVariables["npm_config_fund"] = "false";
            CommandProcessor.FitPath(info);

            var lines = new Queue<string>();
            void Keep(string line)
            {
                if (string.IsNullOrWhiteSpace(line))
                    return;
                lock (lines)
                {
                    lines.Enqueue(line.TrimEnd());
                    while (lines.Count > 12)
                        lines.Dequeue();
                }
            }

            using (var process = new Process { StartInfo = info, EnableRaisingEvents = true })
            {
                var finished = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                process.OutputDataReceived += (s, e) => Keep(e.Data);
                process.ErrorDataReceived += (s, e) => Keep(e.Data);
                process.Exited += (s, e) => finished.TrySetResult(process.ExitCode);
                process.Start();
                process.StandardInput.Close();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                if (process.HasExited)
                    finished.TrySetResult(process.ExitCode);

                using (var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
                {
                    limit.CancelAfter(timeout);
                    using (limit.Token.Register(() => finished.TrySetCanceled()))
                    {
                        int exit;
                        try
                        {
                            exit = await finished.Task.ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            try
                            {
                                if (!process.HasExited)
                                    EngineProcess.KillTree(process); // npm and the shim run through other processes
                            }
                            catch (Exception ex) when (ex is InvalidOperationException || ex is System.ComponentModel.Win32Exception)
                            {
                            }
                            if (cancellation.IsCancellationRequested)
                                throw;
                            return new EngineInstallResult { Succeeded = false, Output = Loc.F("The installation did not finish in {0} minutes.", (int)timeout.TotalMinutes) };
                        }

                        process.WaitForExit(); // the output handlers finish after the exit event
                        string text;
                        lock (lines)
                            text = string.Join("\n", lines);
                        return new EngineInstallResult { Succeeded = exit == 0, Output = text };
                    }
                }
            }
        }
    }
}
