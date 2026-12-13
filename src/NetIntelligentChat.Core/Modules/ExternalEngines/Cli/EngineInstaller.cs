using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NetIntelligentChat.Core.Localization;
using NetIntelligentChat.Core.Rpc;
using NetIntelligentChat.Core.Settings;

namespace NetIntelligentChat.Core.Acp
{
    /// <summary>What "Install" would run for a catalog CLI. Shown to the user before anything starts.</summary>
    public sealed class EngineInstallPlan
    {
        public bool Allowed { get; set; }

        /// <summary>Why it cannot be done (no npm package for this program, Node.js is not installed).</summary>
        public string Reason { get; set; }

        public string FileName { get; set; }
        public string[] Arguments { get; set; } = new string[0];

        /// <summary>Folder the program is installed into: a private npm prefix inside the chat's data folder, so no administrator rights are needed and nothing else on the computer changes.</summary>
        public string Prefix { get; set; }

        public string CommandLine => (FileName == null ? "" : Path.GetFileName(FileName) + " ") + ArgumentQuoting.Join(Arguments);
    }

    public sealed class EngineInstallResult
    {
        public bool Succeeded { get; set; }

        /// <summary>The last lines of what npm printed (the reason when it failed).</summary>
        public string Output { get; set; }
    }

    /// <summary>
    /// Installs an npm-based agent CLI for the current user with <c>npm install -g --prefix</c> into the chat's data folder. The prefix folder is on the
    /// search path of <see cref="EngineLocator"/>, so the program is found without editing PATH.
    /// </summary>
    public static class EngineInstaller
    {
        public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(6);

        private static readonly string[] NpmNames = { "npm.cmd", "npm.exe", "npm" };

        /// <summary>The folder CLIs are installed into.</summary>
        public static string PrefixOf(ChatPaths paths) => Path.Combine(paths.Root, "engines", "npm");

        public static EngineInstallPlan Plan(CliEngine engine, ChatPaths paths, string pathVariable, IEnumerable<string> extraDirectories)
        {
            var plan = new EngineInstallPlan { Prefix = PrefixOf(paths) };
            if (string.IsNullOrWhiteSpace(engine.NpxPackage))
            {
                plan.Reason = string.IsNullOrWhiteSpace(engine.InstallHint)
                    ? Loc.F("{0} is not an npm package, so the chat cannot install it.", engine.Name)
                    : Loc.F("{0} is not an npm package, so the chat cannot install it.", engine.Name) + " " + Loc.T(engine.InstallHint);
                return plan;
            }

            var npm = EngineLocator.FindByNames(NpmNames, null, pathVariable, extraDirectories);
            if (npm == null)
            {
                plan.Reason = Loc.T("Node.js (npm) is not installed. Install Node.js LTS from nodejs.org, then press Install again.");
                return plan;
            }

            plan.FileName = npm;
            plan.Arguments = new[] { "install", "-g", "--prefix", plan.Prefix, engine.NpxPackage, "--no-audit", "--no-fund", "--loglevel=error" };
            plan.Allowed = true;
            return plan;
        }

        public static async Task<EngineInstallResult> RunAsync(EngineInstallPlan plan, TimeSpan timeout, CancellationToken cancellation)
        {
            if (!plan.Allowed)
                throw new InvalidOperationException(plan.Reason);

            Directory.CreateDirectory(plan.Prefix);
            var fileName = plan.FileName;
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
                                    process.Kill();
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
