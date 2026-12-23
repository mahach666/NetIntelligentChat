using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NetIntelligentChat.Core.Localization;
using NetIntelligentChat.Core.Rpc;

namespace NetIntelligentChat.Core.Acp
{
    /// <summary>What a terminal sign-in would run, shown to the user before anything starts.</summary>
    public sealed class TerminalSignInPlan
    {
        public bool Allowed { get; set; }

        /// <summary>Why it is not allowed (batch-file shims re-parse arguments, odd arguments).</summary>
        public string Reason { get; set; }

        /// <summary>The program that runs (a batch file shim, an executable, or the engine's own sign-in program).</summary>
        public string FileName { get; set; }

        public string[] Arguments { get; set; } = new string[0];
        public IDictionary<string, string> Environment { get; set; } = new Dictionary<string, string>();

        /// <summary>true: <see cref="FileName"/> is a batch file (npm shims are), so it runs through the command processor. Allowed only for plain arguments.</summary>
        public bool ThroughShell { get; set; }

        /// <summary>Environment entries of the method that were not applied because they change how programs are found, loaded or trusted.</summary>
        public string[] SkippedEnvironment { get; set; } = new string[0];

        /// <summary>What to do in the console window (English text, translate when showing); null: nothing to add. Set for the catalog's console sign-in.</summary>
        public string Note { get; set; }

        /// <summary>The command line for the confirmation text.</summary>
        public string CommandLine => (FileName == null ? "" : Path.GetFileName(FileName) + " ") + ArgumentQuoting.Join(Arguments);
    }

    /// <summary>What the Sign in button does for an engine.</summary>
    public sealed class SignInChoice
    {
        /// <summary>The kind of sign-in to run; null: the chat cannot sign in for this engine (the user has to add a key, see <see cref="Variables"/>).</summary>
        public AcpAuthKind? Kind { get; set; }

        /// <summary>The method to run (for <see cref="AcpAuthKind.Browser"/> and <see cref="AcpAuthKind.Terminal"/>).</summary>
        public AcpAuthMethod Method { get; set; }

        /// <summary>When nothing can be run: names of the environment variables the engine reads a key from (may be empty).</summary>
        public string[] Variables { get; set; } = new string[0];
    }

    /// <summary>
    /// Signing in to an engine that needs it. The engine does the sign-in itself, the chat never sees a password, token or cookie:
    /// either the engine's own flow runs inside the ACP call <c>authenticate</c> (usually a login page in the browser), or the same program
    /// is started in a console window with the arguments the engine named (ACP "terminal" method).
    /// </summary>
    public static class EngineSignIn
    {
        public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(5);

        private static readonly string[] BlockedEnvironment =
        {
            "PATH", "PATHEXT", "COMSPEC", "NODE_OPTIONS", "NODE_PATH", "PYTHONPATH", "PYTHONHOME", "PYTHONSTARTUP",
            "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "NO_PROXY", "SSL_CERT_FILE", "SSL_CERT_DIR", "NODE_EXTRA_CA_CERTS",
            "REQUESTS_CA_BUNDLE", "CURL_CA_BUNDLE",
        };

        /// <summary>
        /// Picks how to sign in: the engine's own login page (an <c>agent</c> method that does not need a key) first, then a console sign-in the engine
        /// describes, then the catalog's console command for programs that cannot sign in over ACP. Methods the catalog does not allow are left out.
        /// </summary>
        public static SignInChoice Choose(EngineLaunch launch, IEnumerable<AcpAuthMethod> methods)
        {
            var allowed = launch?.AllowedAuthMethods;
            var usable = (methods ?? Enumerable.Empty<AcpAuthMethod>())
                .Where(m => allowed == null || allowed.Contains(m.Id, StringComparer.Ordinal)).ToList();

            var browser = AcpAuthChoice.Browser(usable);
            if (browser != null)
                return new SignInChoice { Kind = AcpAuthKind.Browser, Method = browser };

            var terminal = AcpAuthChoice.Terminal(usable);
            if (terminal != null)
                return new SignInChoice { Kind = AcpAuthKind.Terminal, Method = terminal };

            var console = launch?.ConsoleSignIn;
            if (console != null && !string.IsNullOrEmpty(console.FileName))
            {
                return new SignInChoice
                {
                    Kind = AcpAuthKind.Terminal,
                    Method = new AcpAuthMethod
                    {
                        Id = "console",
                        Name = console.DisplayName,
                        Type = AcpAuthMethod.TerminalType,
                        Command = console.FileName,
                        Args = console.Arguments ?? new string[0],
                        Description = console.SignInNote,
                    },
                };
            }

            return new SignInChoice { Variables = AcpAuthChoice.Keys(usable).SelectMany(m => m.Variables).Distinct().ToArray() };
        }

        /// <summary>Runs the engine's own sign-in (method of type <c>agent</c>) and checks that a session can be opened afterwards.</summary>
        public static async Task<EngineProbeResult> RunAgentMethodAsync(
            EngineLaunch launch, AcpAuthMethod method, string workingDirectory, TimeSpan timeout, CancellationToken cancellation, string testMessage = null)
        {
            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            {
                limit.CancelAfter(timeout);
                EngineProcess engine = null;
                JsonRpcPeer peer = null;
                AcpClient acp = null;
                try
                {
                    engine = EngineProcess.Start(launch);
                    peer = new JsonRpcPeer(engine.Output, engine.Input);
                    var handler = new RefusingAcpHandler();
                    acp = new AcpClient(peer, handler);
                    peer.Start();

                    var initialized = await acp.InitializeAsync("NetIntelligentChat", "sign-in", limit.Token).ConfigureAwait(false);
                    await acp.AuthenticateAsync(method.Id, limit.Token).ConfigureAwait(false);
                    var info = await acp.NewSessionAsync(workingDirectory, new AcpMcpServer[0], limit.Token).ConfigureAwait(false);
                    var result = new EngineProbeResult
                    {
                        Status = EngineProbeStatus.Ready,
                        AgentName = initialized.AgentName,
                        AgentVersion = initialized.AgentVersion,
                        CurrentModelId = info.CurrentModelId,
                        Models = info.Models,
                        AuthMethods = initialized.AuthMethodDetails,
                        Message = Loc.F("Signed in to {0}.", launch.DisplayName),
                    };
                    if (!string.IsNullOrEmpty(testMessage))
                        await EngineProbe.AskAsync(acp, handler, info, launch, testMessage, result, limit.Token).ConfigureAwait(false);
                    return result;
                }
                catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
                {
                    return Failed(Loc.F("Signing in to {0} was not completed in time. Try again.", launch.DisplayName));
                }
                catch (Exception ex) when (ex is PeerClosedException || ex is JsonRpcException || ex is System.ComponentModel.Win32Exception || ex is System.IO.IOException)
                {
                    return Failed(Loc.F("Signing in to {0} failed: {1}", launch.DisplayName, ex is JsonRpcException rpc ? AcpClient.Describe(rpc) : ex.Message));
                }
                finally
                {
                    acp?.Shutdown();
                    try
                    {
                        peer?.Dispose();
                    }
                    catch (Exception ex) when (ex is System.IO.IOException || ex is ObjectDisposedException)
                    {
                    }
                    engine?.Dispose();
                }
            }
        }

        /// <summary>
        /// What a terminal method would start: the program of the method (when the engine names one) or the program the engine was started with,
        /// and the method's arguments. A batch file (every npm-installed CLI is one on Windows) runs through the command processor, which re-parses
        /// arguments, so it is allowed only when the file name and every argument are plain text without the characters cmd.exe treats specially.
        /// </summary>
        public static TerminalSignInPlan PlanTerminal(EngineLaunch launch, AcpAuthMethod method)
        {
            var own = !string.IsNullOrWhiteSpace(method.Command);
            var plan = new TerminalSignInPlan
            {
                FileName = own ? method.Command : launch.FileName,
                Note = method.Id == "console" && !string.IsNullOrWhiteSpace(method.Description) ? method.Description : null, // the catalog's own text; an engine's description is not shown as advice
            };
            if (own && (!Path.IsPathRooted(method.Command) || !File.Exists(method.Command)))
            {
                plan.Reason = Loc.F("{0} named a program for the sign-in that is not on this computer: {1}", launch.DisplayName, method.Command);
                return plan;
            }

            var args = (method.Args ?? new string[0]).ToArray();
            if (args.Length > 20 || args.Any(a => a == null || a.Length > 200 || a.Any(char.IsControl)))
            {
                plan.Reason = Loc.T("The engine asked for unusual sign-in arguments, so the chat does not run them.");
                return plan;
            }

            plan.Arguments = (own ? new string[0] : launch.Arguments ?? new string[0]).Concat(args).ToArray();
            var extension = Path.GetExtension(plan.FileName ?? "")?.ToLowerInvariant();
            plan.ThroughShell = extension == ".cmd" || extension == ".bat";
            // On Windows the console window is started through the command processor (batch files need it; it also keeps the window open when
            // the sign-in fails). cmd.exe re-parses its command line, so everything it would treat specially is refused.
            if (IsWindows && (plan.FileName.IndexOfAny(ShellSpecial) >= 0 || plan.Arguments.Any(a => !PlainArgument.IsMatch(a))))
            {
                plan.Reason = plan.ThroughShell
                    ? Loc.F("{0} is started through a batch file, and its sign-in arguments are not plain enough to pass through the command processor safely. Run it yourself once in a terminal and sign in there.", launch.DisplayName)
                    : Loc.F("The sign-in arguments of {0} are not plain enough to start a console safely. Run it yourself once in a terminal and sign in there.", launch.DisplayName);
                plan.ThroughShell = false;
                return plan;
            }

            var skipped = new List<string>();
            foreach (var pair in launch.Environment ?? new Dictionary<string, string>())
                plan.Environment[pair.Key] = pair.Value;
            foreach (var pair in method.Env ?? new Dictionary<string, string>())
            {
                if (BlockedEnvironment.Contains(pair.Key, StringComparer.OrdinalIgnoreCase) || pair.Key.StartsWith("LD_", StringComparison.OrdinalIgnoreCase) || pair.Key.StartsWith("DYLD_", StringComparison.OrdinalIgnoreCase))
                    skipped.Add(pair.Key);
                else
                    plan.Environment[pair.Key] = pair.Value;
            }
            plan.SkippedEnvironment = skipped.ToArray();
            plan.Allowed = true;
            return plan;
        }

        /// <summary>For tests: pretend to be (or not to be) Windows when checking the console sign-in plan.</summary>
        internal static bool? WindowsRulesForTests { get; set; }

        private static bool IsWindows => WindowsRulesForTests ?? System.Environment.OSVersion.Platform == PlatformID.Win32NT;

        private static readonly char[] ShellSpecial = { '&', '|', '<', '>', '^', '%', '!', '"', '`' };
        private static readonly System.Text.RegularExpressions.Regex PlainArgument = new System.Text.RegularExpressions.Regex(@"^[A-Za-z0-9_.:=/\\@+,-]+$", System.Text.RegularExpressions.RegexOptions.Compiled);

        /// <summary>Starts the plan in a visible console window and waits for it to close. Returns the exit code (0: signed in).</summary>
        public static async Task<int> RunTerminalAsync(TerminalSignInPlan plan, string workingDirectory, TimeSpan timeout, CancellationToken cancellation)
        {
            if (!plan.Allowed)
                throw new InvalidOperationException(plan.Reason);

            var fileName = plan.FileName;
            var arguments = ArgumentQuoting.Join(plan.Arguments);
            if (System.Environment.OSVersion.Platform == PlatformID.Win32NT)
            {
                // Through the command processor: batch files need it, and a failed sign-in keeps its window open (pause) so that the user can read why.
                var line = ArgumentQuoting.Join(new[] { plan.FileName }.Concat(plan.Arguments));
                arguments = "/d /s /c \"" + line + " & if errorlevel 1 pause\"";
                fileName = System.Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
            }

            var info = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                WorkingDirectory = string.IsNullOrEmpty(workingDirectory) ? Directory.GetCurrentDirectory() : workingDirectory,
                UseShellExecute = false,
                CreateNoWindow = false,
            };
            foreach (var pair in plan.Environment)
            {
                if (pair.Value == null)
                    info.EnvironmentVariables.Remove(pair.Key);
                else
                    info.EnvironmentVariables[pair.Key] = pair.Value;
            }
            CommandProcessor.FitPath(info);

            using (var process = Process.Start(info))
            {
                if (process == null)
                    throw new IOException(Loc.T("The program did not start."));
                var finished = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
                process.EnableRaisingEvents = true;
                process.Exited += (s, e) => finished.TrySetResult(process.ExitCode);
                if (process.HasExited)
                    finished.TrySetResult(process.ExitCode);

                using (var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
                {
                    limit.CancelAfter(timeout);
                    using (limit.Token.Register(() => finished.TrySetCanceled()))
                    {
                        try
                        {
                            return await finished.Task.ConfigureAwait(false);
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
                            throw;
                        }
                    }
                }
            }
        }

        private static EngineProbeResult Failed(string message) => new EngineProbeResult { Status = EngineProbeStatus.Failed, Message = message };
    }
}
