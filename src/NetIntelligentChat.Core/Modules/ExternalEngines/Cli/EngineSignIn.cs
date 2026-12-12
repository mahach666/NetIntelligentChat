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

        public string FileName { get; set; }
        public string[] Arguments { get; set; } = new string[0];
        public IDictionary<string, string> Environment { get; set; } = new Dictionary<string, string>();

        /// <summary>Environment entries of the method that were not applied because they change how programs are found, loaded or trusted.</summary>
        public string[] SkippedEnvironment { get; set; } = new string[0];

        /// <summary>The command line for the confirmation text.</summary>
        public string CommandLine => (FileName == null ? "" : Path.GetFileName(FileName) + " ") + ArgumentQuoting.Join(Arguments);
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

        /// <summary>Runs the engine's own sign-in (method of type <c>agent</c>) and checks that a session can be opened afterwards.</summary>
        public static async Task<EngineProbeResult> RunAgentMethodAsync(
            EngineLaunch launch, AcpAuthMethod method, string workingDirectory, TimeSpan timeout, CancellationToken cancellation)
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
                    acp = new AcpClient(peer, new RefusingAcpHandler());
                    peer.Start();

                    var initialized = await acp.InitializeAsync("NetIntelligentChat", "sign-in", limit.Token).ConfigureAwait(false);
                    await acp.AuthenticateAsync(method.Id, limit.Token).ConfigureAwait(false);
                    var info = await acp.NewSessionAsync(workingDirectory, new AcpMcpServer[0], limit.Token).ConfigureAwait(false);
                    return new EngineProbeResult
                    {
                        Status = EngineProbeStatus.Ready,
                        AgentName = initialized.AgentName,
                        AgentVersion = initialized.AgentVersion,
                        CurrentModelId = info.CurrentModelId,
                        Models = info.Models,
                        AuthMethods = initialized.AuthMethodDetails,
                        Message = Loc.F("Signed in to {0}.", launch.DisplayName),
                    };
                }
                catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
                {
                    return Failed(Loc.F("Signing in to {0} was not completed in time. Try again.", launch.DisplayName));
                }
                catch (Exception ex) when (ex is PeerClosedException || ex is JsonRpcException || ex is System.ComponentModel.Win32Exception || ex is System.IO.IOException)
                {
                    return Failed(Loc.F("Signing in to {0} failed: {1}", launch.DisplayName, ex.Message));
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

        /// <summary>What a terminal method would start. Not allowed for batch-file shims, because cmd.exe re-parses their arguments.</summary>
        public static TerminalSignInPlan PlanTerminal(EngineLaunch launch, AcpAuthMethod method)
        {
            var plan = new TerminalSignInPlan { FileName = launch.FileName };
            var extension = Path.GetExtension(launch.FileName ?? "")?.ToLowerInvariant();
            if (extension == ".cmd" || extension == ".bat")
            {
                plan.Reason = Loc.F("{0} is started through a batch file, which a console sign-in cannot start safely. Run it yourself once in a terminal and sign in there.", launch.DisplayName);
                return plan;
            }

            var args = (method.Args ?? new string[0]).ToArray();
            if (args.Length > 20 || args.Any(a => a == null || a.Length > 200 || a.Any(char.IsControl)))
            {
                plan.Reason = Loc.T("The engine asked for unusual sign-in arguments, so the chat does not run them.");
                return plan;
            }

            plan.Arguments = (launch.Arguments ?? new string[0]).Concat(args).ToArray();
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

        /// <summary>Starts the plan in a visible console window and waits for it to close. Returns the exit code (0: signed in).</summary>
        public static async Task<int> RunTerminalAsync(TerminalSignInPlan plan, string workingDirectory, TimeSpan timeout, CancellationToken cancellation)
        {
            if (!plan.Allowed)
                throw new InvalidOperationException(plan.Reason);

            var info = new ProcessStartInfo
            {
                FileName = plan.FileName,
                Arguments = ArgumentQuoting.Join(plan.Arguments),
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
