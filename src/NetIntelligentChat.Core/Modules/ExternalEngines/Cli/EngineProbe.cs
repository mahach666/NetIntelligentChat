using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.Localization;
using NetIntelligentChat.Core.Rpc;

namespace NetIntelligentChat.Core.Acp
{
    public enum EngineProbeStatus
    {
        /// <summary>The engine started, answered the handshake and opened a session.</summary>
        Ready,

        /// <summary>The engine started but wants the user to sign in before it opens a session.</summary>
        SignInRequired,

        /// <summary>The engine did not start or did not answer; <see cref="EngineProbeResult.Message"/> says why.</summary>
        Failed,
    }

    public sealed class EngineProbeResult
    {
        public EngineProbeStatus Status { get; set; }

        /// <summary>One or two sentences for the settings window.</summary>
        public string Message { get; set; }

        public string AgentName { get; set; }
        public string AgentVersion { get; set; }
        public string CurrentModelId { get; set; }
        public AcpModelChoice[] Models { get; set; } = new AcpModelChoice[0];
        public AcpAuthMethod[] AuthMethods { get; set; } = new AcpAuthMethod[0];

        /// <summary>A problem the program did not show yet but will (empty: none). Now: the program's Node.js ignores the certificates Windows trusts, see <see cref="NodeTrust"/>.</summary>
        public string Warning { get; set; } = "";

        /// <summary>The last lines the engine wrote to stderr (helps when it failed to start).</summary>
        public string Diagnostics { get; set; }
    }

    /// <summary>
    /// The settings window's "Test" button for an external engine: starts the program, does the ACP handshake and opens one session
    /// without the application's tools, then (when a test message is given) asks it for a one-word answer, then stops it. Shows whether it starts,
    /// which models it offers, whether it needs a sign-in and whether it really answers: many programs open a session without being signed in
    /// and fail only on the first message. Never signs in.
    /// </summary>
    public static class EngineProbe
    {
        public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(90);

        /// <summary>The message the settings window sends to prove that the program answers (a few tokens).</summary>
        public const string DefaultTestMessage = "Reply with the single word OK.";

        /// <summary>The answer text or the error says the program has no credentials.</summary>
        private static readonly System.Text.RegularExpressions.Regex NotSignedIn = new System.Text.RegularExpressions.Regex(
            @"auth(entication|orization)? (required|error|failed)|not (signed|logged)[ -]?in|isn't signed in|log ?in|sign ?in|api[ _-]?key|credential|unauthori[sz]ed|\b401\b|\b403\b|no provider configured",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

        public static async Task<EngineProbeResult> RunAsync(EngineLaunch launch, string workingDirectory, TimeSpan timeout, CancellationToken cancellation, string testMessage = null)
        {
            if (launch.Protocol == EngineProtocol.ClaudeStream)
                return await Claude.ClaudeProbe.RunAsync(launch, timeout, cancellation, testMessage).ConfigureAwait(false);

            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            {
                limit.CancelAfter(timeout);
                EngineProcess engine = null;
                JsonRpcPeer peer = null;
                AcpClient acp = null;
                var initialized = new AcpInitializeResult();
                var sessionOpened = false;
                var warning = launch.NodeBased
                    ? NodeTrust.Warning(await Task.Run(() => NodeTrust.Inspect(launch, System.Environment.GetEnvironmentVariable("PATH"), TimeSpan.FromSeconds(10)), CancellationToken.None).ConfigureAwait(false))
                    : "";
                try
                {
                    engine = EngineProcess.Start(launch);
                    peer = new JsonRpcPeer(engine.Output, engine.Input);
                    var handler = new RefusingAcpHandler();
                    acp = new AcpClient(peer, handler);
                    peer.Start();

                    initialized = await acp.InitializeAsync("NetIntelligentChat", "probe", limit.Token).ConfigureAwait(false);
                    var info = await acp.NewSessionAsync(workingDirectory, new AcpMcpServer[0], limit.Token).ConfigureAwait(false);
                    sessionOpened = true;
                    var result = new EngineProbeResult
                    {
                        Status = EngineProbeStatus.Ready,
                        AgentName = initialized.AgentName,
                        AgentVersion = initialized.AgentVersion,
                        CurrentModelId = info.CurrentModelId,
                        Models = info.Models,
                        AuthMethods = initialized.AuthMethodDetails,
                        Message = Describe(initialized, info),
                        Warning = warning,
                    };
                    if (!string.IsNullOrEmpty(testMessage))
                        await AskAsync(acp, handler, info, launch, testMessage, result, limit.Token).ConfigureAwait(false);
                    return result;
                }
                catch (JsonRpcException ex) when (AcpClient.IsAuthRequired(ex))
                {
                    return new EngineProbeResult
                    {
                        Status = EngineProbeStatus.SignInRequired,
                        AgentName = initialized.AgentName,
                        AgentVersion = initialized.AgentVersion,
                        AuthMethods = initialized.AuthMethodDetails,
                        Message = Loc.F("{0} started but needs you to sign in. Press Sign in.", launch.DisplayName),
                        Warning = warning,
                    };
                }
                catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
                {
                    var seconds = (int)timeout.TotalSeconds;
                    // A program that opens a session but stays silent on the first message is often waiting for a sign-in it never reports (Kilo): keep the
                    // sign-in methods it announced and let the Sign in button run the sign-in.
                    var canSignIn = sessionOpened && (initialized.AuthMethodDetails.Length > 0 || launch.ConsoleSignIn != null);
                    var silent = Failed(launch, engine, canSignIn
                        ? Loc.F("{0} opened a session but did not answer the test message in {1} seconds. It may be waiting for you to sign in: press Sign in.", launch.DisplayName, seconds)
                        : Loc.F("{0} did not answer in {1} seconds.", launch.DisplayName, seconds));
                    silent.AuthMethods = initialized.AuthMethodDetails;
                    silent.AgentName = initialized.AgentName;
                    silent.AgentVersion = initialized.AgentVersion;
                    silent.Warning = warning;
                    if (canSignIn)
                        silent.Status = EngineProbeStatus.SignInRequired;
                    return silent;
                }
                catch (Exception ex) when (ex is PeerClosedException || ex is JsonRpcException || ex is System.ComponentModel.Win32Exception || ex is System.IO.IOException)
                {
                    if (ex is PeerClosedException && engine != null)
                        await engine.FinalStderrAsync().ConfigureAwait(false); // the reason may still be on its way
                    var failed = Failed(launch, engine, Loc.F("Could not start {0}: {1}", launch.DisplayName, ex is JsonRpcException rpc ? AcpClient.Describe(rpc) : ex.Message));
                    failed.Warning = warning;
                    return failed;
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

        /// <summary>Sends the test message and turns the outcome into the result's status and message.</summary>
        internal static async Task AskAsync(AcpClient acp, RefusingAcpHandler handler, AcpSessionInfo info, EngineLaunch launch, string testMessage, EngineProbeResult result, CancellationToken cancellation)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            string stop;
            try
            {
                stop = await acp.PromptAsync(info.SessionId, testMessage, cancellation).ConfigureAwait(false);
            }
            catch (JsonRpcException ex)
            {
                var detail = AcpClient.Describe(ex);
                result.Status = AcpClient.IsAuthRequired(ex) || NotSignedIn.IsMatch(detail) ? EngineProbeStatus.SignInRequired : EngineProbeStatus.Failed;
                result.Message = result.Status == EngineProbeStatus.SignInRequired
                    ? Loc.F("{0} started but is not signed in: {1}", launch.DisplayName, detail)
                    : EngineHints.Add(Loc.F("{0} started but could not answer the test message: {1}", launch.DisplayName, detail), detail);
                return;
            }

            var answer = handler.Answer.Trim();
            if (answer.Length == 0)
            {
                result.Status = EngineProbeStatus.Failed;
                result.Message = Loc.F("{0} started but sent no answer to the test message (it stopped with “{1}”).", launch.DisplayName, stop);
                return;
            }
            if (answer.Length < 600 && EngineHints.IsCertificateError(answer))
            {
                // Some programs report a failed connection as the text of the answer.
                result.Status = EngineProbeStatus.Failed;
                result.Message = EngineHints.Add(Loc.F("{0} started but could not answer the test message: {1}", launch.DisplayName, answer), answer);
                return;
            }
            if (NotSignedIn.IsMatch(answer) && answer.Length < 400)
            {
                // Some programs report a missing sign-in as the text of the answer.
                result.Status = EngineProbeStatus.SignInRequired;
                result.Message = Loc.F("{0} started but is not signed in: {1}", launch.DisplayName, answer);
                return;
            }
            result.Message += " " + Loc.F("It answered the test message in {0} s.", Math.Max(1, (int)Math.Round(watch.Elapsed.TotalSeconds)));
        }

        private static EngineProbeResult Failed(EngineLaunch launch, EngineProcess engine, string message)
        {
            var stderr = engine?.RecentStderr() ?? "";
            var tail = EngineProcess.LastLines(stderr, 6);
            return new EngineProbeResult
            {
                Status = EngineProbeStatus.Failed,
                Message = EngineHints.Add(message + (tail.Length == 0 ? "" : "\n" + tail), stderr),
                Diagnostics = tail,
            };
        }

        private static string Describe(AcpInitializeResult initialized, AcpSessionInfo info)
        {
            var name = string.IsNullOrWhiteSpace(initialized.AgentName) ? "" : initialized.AgentName + (string.IsNullOrWhiteSpace(initialized.AgentVersion) ? "" : " " + initialized.AgentVersion) + ". ";
            var models = info.Models.Length == 0
                ? Loc.T("The engine did not list models; type a model name if you need a specific one.")
                : Loc.F("Models offered: {0}.", info.Models.Length);
            return Loc.T("Works.") + " " + name + models;
        }
    }

    /// <summary>The probe and the sign-in never let the engine do anything: a permission request is cancelled. The text of an answer is kept for the test message.</summary>
    internal sealed class RefusingAcpHandler : IAcpHandler
    {
        private readonly System.Text.StringBuilder _answer = new System.Text.StringBuilder();

        public string Answer
        {
            get
            {
                lock (_answer)
                    return _answer.ToString();
            }
        }

        public void OnUpdate(string sessionId, AcpUpdate update)
        {
            if (update.Kind != AcpUpdateKind.AgentMessage || string.IsNullOrEmpty(update.Text))
                return;
            lock (_answer)
            {
                if (_answer.Length < 4000)
                    _answer.Append(update.Text);
            }
        }

        public Task<AcpPermissionDecision> OnPermissionAsync(AcpPermissionRequest request, CancellationToken cancellation) =>
            Task.FromResult(AcpPermissionDecision.Cancel());
    }
}
