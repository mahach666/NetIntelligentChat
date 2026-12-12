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

        /// <summary>The last lines the engine wrote to stderr (helps when it failed to start).</summary>
        public string Diagnostics { get; set; }
    }

    /// <summary>
    /// The settings window's "Test" button for an external engine: starts the program, does the ACP handshake and opens one session
    /// without the application's tools, then stops it. Shows whether it starts, which models it offers and whether it needs a sign-in.
    /// Never signs in and never sends a prompt.
    /// </summary>
    public static class EngineProbe
    {
        public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(60);

        public static async Task<EngineProbeResult> RunAsync(EngineLaunch launch, string workingDirectory, TimeSpan timeout, CancellationToken cancellation)
        {
            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            {
                limit.CancelAfter(timeout);
                EngineProcess engine = null;
                JsonRpcPeer peer = null;
                AcpClient acp = null;
                var initialized = new AcpInitializeResult();
                try
                {
                    engine = EngineProcess.Start(launch);
                    peer = new JsonRpcPeer(engine.Output, engine.Input);
                    acp = new AcpClient(peer, new RefusingAcpHandler());
                    peer.Start();

                    initialized = await acp.InitializeAsync("NetIntelligentChat", "probe", limit.Token).ConfigureAwait(false);
                    var info = await acp.NewSessionAsync(workingDirectory, new AcpMcpServer[0], limit.Token).ConfigureAwait(false);
                    return new EngineProbeResult
                    {
                        Status = EngineProbeStatus.Ready,
                        AgentName = initialized.AgentName,
                        AgentVersion = initialized.AgentVersion,
                        CurrentModelId = info.CurrentModelId,
                        Models = info.Models,
                        AuthMethods = initialized.AuthMethodDetails,
                        Message = Describe(initialized, info),
                    };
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
                    };
                }
                catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
                {
                    return Failed(launch, engine, Loc.F("{0} did not answer in {1} seconds.", launch.DisplayName, (int)timeout.TotalSeconds));
                }
                catch (Exception ex) when (ex is PeerClosedException || ex is JsonRpcException || ex is System.ComponentModel.Win32Exception || ex is System.IO.IOException)
                {
                    return Failed(launch, engine, Loc.F("Could not start {0}: {1}", launch.DisplayName, ex.Message));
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

        private static EngineProbeResult Failed(EngineLaunch launch, EngineProcess engine, string message)
        {
            var stderr = engine?.RecentStderr() ?? "";
            var lines = stderr.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToArray();
            var tail = string.Join("\n", lines.Skip(Math.Max(0, lines.Length - 6)));
            return new EngineProbeResult
            {
                Status = EngineProbeStatus.Failed,
                Message = message + (tail.Length == 0 ? "" : "\n" + tail),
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

    /// <summary>The probe and the sign-in never let the engine do anything: a permission request is cancelled.</summary>
    internal sealed class RefusingAcpHandler : IAcpHandler
    {
        public void OnUpdate(string sessionId, AcpUpdate update)
        {
        }

        public Task<AcpPermissionDecision> OnPermissionAsync(AcpPermissionRequest request, CancellationToken cancellation) =>
            Task.FromResult(AcpPermissionDecision.Cancel());
    }
}
