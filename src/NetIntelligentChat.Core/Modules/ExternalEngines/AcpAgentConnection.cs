using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Acp;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Rpc;
using NetIntelligentChat.Core.Localization;

namespace NetIntelligentChat.Core.Chat
{
    public sealed class AcpConnectionOptions
    {
        public string BridgePath { get; set; }
        public string PipeName { get; set; }
        public SessionSecrets Secrets { get; set; }
        public string SystemPrompt { get; set; }
        public string ModelId { get; set; }
        public bool AskAgentPermissions { get; set; }
        public string WorkingDirectory { get; set; }
        public string ClientName { get; set; } = "NetIntelligentChat";

        /// <summary>The name of the application's tool set for the engine (the host profile, ToolServerName).</summary>
        public string ToolServerName { get; set; } = "app";

        /// <summary>Names of the application's tools that only read data. The engine that asks the chat about every call does not bother the user with them.</summary>
        public string[] ReadTools { get; set; } = new string[0];

        /// <summary>The label of a call of the application's tool for the chat window (tool name, arguments), or null. The arguments are empty while the model is still writing them.</summary>
        public Func<string, JObject, string> DescribeTool { get; set; }

        /// <summary>Whether the user did not confirm the call with this id (<see cref="McpServer.TakeDeclined"/>).</summary>
        public Func<string, bool> TakeDeclined { get; set; }

        public string ClientVersion { get; set; } = "0.1.0";
    }

    /// <summary>
    /// An external engine over the Agent Client Protocol (OpenCode, Goose, your own). Starts the process, runs one ACP session
    /// and gives the engine a bridge to the application's tools. Requires that running external programs is allowed on the computer.
    /// </summary>
    public sealed class AcpAgentConnection : IAttachmentAgent, IAcpHandler
    {
        public const string AllowOnce = "allow_once";

        private readonly EngineLaunch _launch;
        private readonly AcpConnectionOptions _options;
        private readonly IChatSink _sink;
        private readonly Action<string, object> _log;
        private readonly object _gate = new object();

        private EngineProcess _engine;
        private JsonRpcPeer _peer;
        private AcpClient _acp;
        private string _sessionId;
        private string _secret;
        private bool _firstPromptSent;
        private bool _hadEngineBefore;

        public AcpAgentConnection(EngineLaunch launch, AcpConnectionOptions options, IChatSink sink, Action<string, object> log = null)
        {
            _launch = launch ?? throw new ArgumentNullException(nameof(launch));
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _sink = sink ?? throw new ArgumentNullException(nameof(sink));
            _log = log;
        }

        public string DisplayName => _launch.DisplayName;

        public bool IsStarted
        {
            get
            {
                lock (_gate)
                    return _engine != null && !_engine.HasExited && _sessionId != null;
            }
        }

        public async Task StartAsync(CancellationToken cancellation)
        {
            var restarted = _hadEngineBefore;
            Stop();
            try
            {
                await StartEngineAsync(cancellation).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                Stop();
                throw;
            }
            catch (AgentException)
            {
                Stop();
                throw;
            }
            catch (Exception ex) when (ex is PeerClosedException || ex is JsonRpcException || ex is System.ComponentModel.Win32Exception || ex is System.IO.IOException)
            {
                var detail = ex is PeerClosedException ? await FinalDiagnosticsAsync().ConfigureAwait(false) : Diagnostics();
                Stop();
                var reason = ex is JsonRpcException rpc ? AcpClient.Describe(rpc) : ex.Message;
                var text = Loc.F("Could not start the engine: {0}", reason) + (string.IsNullOrWhiteSpace(detail) ? "" : "\n" + LastLines(detail, 6));
                throw new AgentException(EngineHints.Add(text, detail), true, ex);
            }

            _hadEngineBefore = true;
            _firstPromptSent = false;
            if (restarted)
                _sink.Notice(Loc.T("The engine was restarted: the earlier conversation context is lost."));
        }

        public Task<string> PromptAsync(string text, CancellationToken cancellation) =>
            SendPromptAsync(new ChatPrompt(text), cancellation);

        public async Task<string> SendPromptAsync(ChatPrompt prompt, CancellationToken cancellation)
        {
            AcpClient acp;
            string sessionId;
            lock (_gate)
            {
                acp = _acp;
                sessionId = _sessionId;
            }
            if (acp == null || sessionId == null)
                throw new AgentException(Loc.T("The engine is not running."), true);

            try
            {
                if (!acp.SupportsImages && prompt.Images.Count > 0)
                    _sink.Notice(Loc.T("Images unavailable. Only text will be sent."));
                var text = BuildPrompt(acp.SupportsImages ? prompt.Text : prompt.TextOnly);
                var stop = await acp.PromptAsync(sessionId, text, prompt.Images, cancellation).ConfigureAwait(false);
                _firstPromptSent = true;
                return stop;
            }
            catch (PeerClosedException ex)
            {
                var detail = await FinalDiagnosticsAsync().ConfigureAwait(false);
                throw new AgentException(Loc.T("The engine exited during the answer.") + (string.IsNullOrWhiteSpace(detail) ? "" : "\n" + LastLines(detail, 6)), true, ex);
            }
            catch (JsonRpcException ex)
            {
                _log?.Invoke("prompt-error", new { ex.Code, ex.Message });
                var described = AcpClient.Describe(ex);
                throw new AgentException(EngineHints.Add(Loc.F("The engine returned an error: {0}", described), described), false, ex);
            }
        }

        public void Cancel()
        {
            AcpClient acp;
            string sessionId;
            lock (_gate)
            {
                acp = _acp;
                sessionId = _sessionId;
            }
            if (acp != null && sessionId != null)
                acp.Cancel(sessionId);
        }

        private Task<string> FinalDiagnosticsAsync()
        {
            lock (_gate)
                return _engine?.FinalStderrAsync() ?? Task.FromResult("");
        }

        public string Diagnostics()
        {
            lock (_gate)
                return _engine?.RecentStderr() ?? "";
        }

        public void Stop()
        {
            EngineProcess engine;
            JsonRpcPeer peer;
            AcpClient acp;
            string secret;
            lock (_gate)
            {
                engine = _engine;
                peer = _peer;
                acp = _acp;
                secret = _secret;
                _engine = null;
                _peer = null;
                _acp = null;
                _sessionId = null;
                _secret = null;
            }
            acp?.Shutdown();
            if (secret != null)
                _options.Secrets.Revoke(secret);
            try
            {
                peer?.Dispose();
            }
            catch (Exception ex) when (ex is System.IO.IOException || ex is ObjectDisposedException)
            {
            }
            engine?.Dispose();
        }

        public void Dispose() => Stop();

        private string BuildPrompt(string text)
        {
            if (_launch.SystemPromptDelivered || _firstPromptSent || string.IsNullOrWhiteSpace(_options.SystemPrompt))
                return text;
            return "[Instructions for the assistant]\n" + _options.SystemPrompt + "\n\n[User request]\n" + text;
        }

        private async Task StartEngineAsync(CancellationToken cancellation)
        {
            _log?.Invoke("engine-start", new { _launch.DisplayName, _launch.FileName, _launch.Arguments });
            var engine = EngineProcess.Start(_launch);
            engine.StderrLine += line => _log?.Invoke("engine-stderr", line);
            engine.Exited += (s, e) => _log?.Invoke("engine-exit", null);

            var peer = new JsonRpcPeer(engine.Output, engine.Input);
            peer.OnNoise = line => _log?.Invoke("engine-noise", line);
            var acp = new AcpClient(peer, this);
            lock (_gate)
            {
                _engine = engine;
                _peer = peer;
                _acp = acp;
            }
            peer.Start();

            var initialized = await acp.InitializeAsync(_options.ClientName, _options.ClientVersion, cancellation).ConfigureAwait(false);

            var secret = _options.Secrets.Issue();
            lock (_gate)
                _secret = secret;
            var bridge = new AcpMcpServer
            {
                Name = _options.ToolServerName,
                Command = _options.BridgePath,
                Env = new Dictionary<string, string>
                {
                    ["NIC_BRIDGE_PIPE"] = _options.PipeName,
                    ["NIC_BRIDGE_SECRET"] = secret,
                },
            };
            AcpSessionInfo info;
            try
            {
                info = await acp.NewSessionAsync(_options.WorkingDirectory, new[] { bridge }, cancellation).ConfigureAwait(false);
            }
            catch (JsonRpcException ex) when (AcpClient.IsAuthRequired(ex))
            {
                await SignInAsync(acp, initialized, ex, cancellation).ConfigureAwait(false);
                info = await acp.NewSessionAsync(_options.WorkingDirectory, new[] { bridge }, cancellation).ConfigureAwait(false);
            }
            lock (_gate)
                _sessionId = info.SessionId;

            var wanted = (_options.ModelId ?? "").Trim();
            if (wanted.Length > 0 && !_launch.ModelAppliedByConfig && wanted != info.CurrentModelId)
            {
                try
                {
                    await acp.SelectModelAsync(info, wanted, cancellation).ConfigureAwait(false);
                }
                catch (JsonRpcException ex)
                {
                    // Choosing a model over ACP is unstable and not every engine has it: stay on the engine's model and say so.
                    _log?.Invoke("set-model-failed", new { wanted, ex.Message });
                    _sink.Notice(Loc.F("The engine did not accept the model choice “{0}”, the default model is used.", wanted));
                }
            }
        }

        /// <summary>
        /// The engine asked for a sign-in: run the engine's own flow (ACP <c>authenticate</c>, usually a login page in the browser) and let the
        /// caller retry. Methods that need a console are not run from a chat start: the settings window does that (<see cref="EngineSignIn"/>).
        /// </summary>
        private async Task SignInAsync(AcpClient acp, AcpInitializeResult initialized, JsonRpcException cause, CancellationToken cancellation)
        {
            var name = _launch.DisplayName;
            var choice = EngineSignIn.Choose(_launch, initialized.AuthMethodDetails);
            var method = choice.Kind == AcpAuthKind.Browser ? choice.Method : null;
            if (method == null)
            {
                if (choice.Kind == null)
                {
                    var variables = string.Join(", ", choice.Variables);
                    throw new AgentException(variables.Length > 0
                        ? Loc.F("{0} needs a key: add {1} to the environment variables of this engine in the chat settings.", name, variables)
                        : Loc.F("{0} needs you to sign in first. Open the chat settings, choose this engine and press Sign in.", name), true, cause);
                }
                throw new AgentException(Loc.F("{0} needs you to sign in first. Open the chat settings, choose this engine and press Sign in.", name), true, cause);
            }

            _log?.Invoke("engine-auth", new { method.Id, method.Name });
            _sink.Notice(Loc.F("Signing in to {0}: finish the sign-in in the browser tab or window that the engine opened.", name));
            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            {
                limit.CancelAfter(SignInTimeout);
                try
                {
                    await acp.AuthenticateAsync(method.Id, limit.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
                {
                    throw new AgentException(Loc.F("Signing in to {0} was not completed in time. Try again.", name), true);
                }
                catch (JsonRpcException ex)
                {
                    throw new AgentException(Loc.F("Signing in to {0} failed: {1}", name, ex.Message), true, ex);
                }
            }
        }

        /// <summary>How long a sign-in started by the engine may take (the user has to finish it in the browser).</summary>
        public static TimeSpan SignInTimeout { get; set; } = TimeSpan.FromMinutes(5);

        private static string LastLines(string text, int count)
        {
            var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToArray();
            return string.Join("\n", lines.Skip(Math.Max(0, lines.Length - count)));
        }

        // ---- IAcpHandler ----

        void IAcpHandler.OnUpdate(string sessionId, AcpUpdate update)
        {
            switch (update.Kind)
            {
                case AcpUpdateKind.AgentMessage:
                    if (!string.IsNullOrEmpty(update.Text))
                        _sink.AssistantText(update.Text);
                    break;
                case AcpUpdateKind.AgentThought:
                    if (!string.IsNullOrEmpty(update.Text))
                        _sink.AssistantThought(update.Text);
                    break;
                case AcpUpdateKind.ToolCall:
                case AcpUpdateKind.ToolCallUpdate:
                    if (!string.IsNullOrEmpty(update.ToolCallId))
                        _sink.ToolActivity(update.ToolCallId, update.Title, update.Status);
                    break;
            }
        }

        async Task<AcpPermissionDecision> IAcpHandler.OnPermissionAsync(AcpPermissionRequest request, CancellationToken cancellation)
        {
            _log?.Invoke("permission-request", new { request.Title, request.Kind, request.ToolCallId });
            if (AutoAllow(request, out var option))
            {
                _log?.Invoke("permission-auto", new { request.ToolCallId, option });
                return AcpPermissionDecision.Select(option);
            }

            var chosen = await _sink.AskPermissionAsync(request, cancellation).ConfigureAwait(false);
            _log?.Invoke("permission-answer", new { request.ToolCallId, chosen });
            return chosen == null ? AcpPermissionDecision.Cancel() : AcpPermissionDecision.Select(chosen);
        }

        /// <summary>
        /// An automatic "allow once" answer only for engines configured by us, and only for ordinary tool calls (kind=other).
        /// Files, the shell, the network and everything else the configuration should have forbidden are always asked from the user.
        /// </summary>
        private bool AutoAllow(AcpPermissionRequest request, out string optionId)
        {
            optionId = null;
            if (!_launch.RestrictedByUs || _options.AskAgentPermissions)
                return false;
            if (!string.IsNullOrEmpty(request.Kind) && request.Kind != "other")
                return false;
            var allowOnce = request.Options?.FirstOrDefault(o => o.Kind == AllowOnce);
            if (allowOnce == null)
                return false;
            optionId = allowOnce.OptionId;
            return true;
        }
    }
}
