using System;
using System.Collections.Generic;
using System.IO;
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

        /// <summary>The reasoning effort in the engine's words; empty: as the engine decides.</summary>
        public string EffortId { get; set; }

        /// <summary>What is known about the engine before its start.</summary>
        public EngineState Known { get; set; }

        /// <summary>Keeps the models the engine offers for the time it does not run.</summary>
        public Action<AcpModelChoice[]> RememberModels { get; set; }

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
    public sealed class AcpAgentConnection : IAttachmentAgent, IAcpHandler, IEngineControls, IWaitsForUser
    {
        public const string AllowOnce = "allow_once";
        private static readonly TimeSpan LimitsTimeout = TimeSpan.FromSeconds(20);
        private static readonly TimeSpan LimitsPause = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan LimitsAge = TimeSpan.FromMinutes(5);

        private readonly EngineLaunch _launch;
        private readonly AcpConnectionOptions _options;
        private readonly IChatSink _sink;
        private readonly Action<string, object> _log;
        private readonly object _gate = new object();
        private readonly EngineStateHolder _state;
        private readonly Dictionary<string, string> _ownEfforts = new Dictionary<string, string>(); // model -> the effort the engine itself had for it

        private string _model; // what is in force; before the start: what the next start applies. Empty: the engine's own
        private string _effort;
        private string _startModel; // the model the session had by itself, before ours was applied
        private volatile AcpSessionInfo _session; // replaced as a whole, never changed
        private DateTime _limitsAsked;
        private EngineProcess _engine;
        private JsonRpcPeer _peer;
        private AcpClient _acp;
        private string _sessionId;
        private string _secret;
        private bool _ready;
        private bool _firstPromptSent;
        private bool _hadEngineBefore;

        public AcpAgentConnection(EngineLaunch launch, AcpConnectionOptions options, IChatSink sink, Action<string, object> log = null)
        {
            _launch = launch ?? throw new ArgumentNullException(nameof(launch));
            _options = options ?? throw new ArgumentNullException(nameof(options));
            _sink = sink ?? throw new ArgumentNullException(nameof(sink));
            _log = log;
            _model = Clean(options.ModelId);
            _effort = Clean(options.EffortId);
            _state = new EngineStateHolder(options.Known, () => StateChanged?.Invoke());
            _state.Update(ShowChoice);
        }

        public string DisplayName => _launch.DisplayName;

        public EngineState State => _state.Current;

        public event Action StateChanged;

        public event Action<bool> WaitingForUser;

        public bool IsStarted
        {
            get
            {
                lock (_gate)
                    return _engine != null && !_engine.HasExited && _sessionId != null;
            }
        }

        public Task StartAsync(CancellationToken cancellation) => StartAsync(true, cancellation);

        public Task PrepareAsync(CancellationToken cancellation) => StartAsync(false, cancellation);

        /// <param name="signIn">The engine may open its login page in the browser.</param>
        private async Task StartAsync(bool signIn, CancellationToken cancellation)
        {
            var restarted = _hadEngineBefore;
            Stop();
            try
            {
                await StartEngineAsync(signIn, cancellation).ConfigureAwait(false);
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
                var text = Loc.F("Could not start the engine: {0}", reason) + (string.IsNullOrWhiteSpace(detail) ? "" : "\n" + EngineProcess.LastLines(detail, 6));
                throw new AgentException(EngineHints.Add(text, detail), true, ex);
            }

            _hadEngineBefore = true;
            _firstPromptSent = false;
            if (restarted)
                _sink.Notice(Loc.T("The engine was restarted. It gets the text of this chat again, but not the earlier results of its tools."));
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
                RefreshLimitsWhenOld();
                return stop;
            }
            catch (PeerClosedException ex)
            {
                var detail = await FinalDiagnosticsAsync().ConfigureAwait(false);
                throw new AgentException(Loc.T("The engine exited during the answer.") + (string.IsNullOrWhiteSpace(detail) ? "" : "\n" + EngineProcess.LastLines(detail, 6)), true, ex);
            }
            catch (JsonRpcException ex)
            {
                _log?.Invoke("prompt-error", new { ex.Code, ex.Message });
                RefreshLimitsWhenOld(); // a refused answer may be a limit that was just reached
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
                _session = null;
                _ready = false;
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

        private async Task StartEngineAsync(bool signIn, CancellationToken cancellation)
        {
            _log?.Invoke("engine-start", new { _launch.DisplayName, _launch.FileName, _launch.Arguments });
            var engine = EngineProcess.Start(_launch);
            engine.StderrLine += line => _log?.Invoke("engine-stderr", line);
            engine.Exited += (s, e) => _log?.Invoke("engine-exit", null);

            var peer = new JsonRpcPeer(engine.Output, engine.Input);
            peer.OnNoise = line => _log?.Invoke("engine-noise", line);
            var acp = new AcpClient(peer, this);
            acp.OnQuota = limits => OnQuota(acp, limits);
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
                await SignInAsync(acp, initialized, ex, signIn, cancellation).ConfigureAwait(false);
                info = await acp.NewSessionAsync(_options.WorkingDirectory, new[] { bridge }, cancellation).ConfigureAwait(false);
            }
            lock (_gate)
            {
                _sessionId = info.SessionId;
                _session = info;
            }

            await ApplyChoiceAsync(acp, initialized, info, cancellation).ConfigureAwait(false);
            lock (_gate)
            {
                _ready = ReferenceEquals(_acp, acp);
                _limitsAsked = default(DateTime);
            }
            _ = RefreshLimitsAsync(CancellationToken.None);
        }

        // ---- model, effort and limits ----

        private static string Clean(string id) => string.IsNullOrWhiteSpace(id) ? "" : id.Trim();

        private void ShowChoice(EngineState state)
        {
            state.ChosenModelId = _model;
            state.ModelId = _model.Length > 0 ? _model : _launch.SessionModelIdsDiffer ? null : _session?.CurrentModelId;
            state.EffortId = _effort.Length == 0 ? null : _effort;
        }

        /// <summary>What the session offers now. The models are left out when their names would not work as the model setting (Goose).</summary>
        private void ShowOffer(EngineState state)
        {
            var session = _session;
            if (session == null)
                return;
            if (!_launch.SessionModelIdsDiffer && session.Models.Length > 0)
                state.Models = session.Models.Select(m => m.ToEngineModel()).ToArray();
            state.Efforts = session.Efforts;
        }

        /// <summary>
        /// Takes a change of the session options. The list that comes with it is the full one: the efforts of another model replace the earlier ones.
        /// </summary>
        private void Accept(Action<AcpSessionInfo> change, JToken options)
        {
            lock (_gate)
            {
                if (_session == null)
                    return;
                var next = _session.Copy();
                change?.Invoke(next);
                AcpClient.ReadOptions(options, next);
                _session = next;
            }
            _state.Update(state =>
            {
                ShowOffer(state);
                ShowChoice(state);
            });
        }

        /// <summary>The session starts on the engine's own model and effort; ours are applied on top.</summary>
        private async Task ApplyChoiceAsync(AcpClient acp, AcpInitializeResult initialized, AcpSessionInfo info, CancellationToken cancellation)
        {
            var model = _model;
            var effort = _effort;
            try
            {
                await ApplyChoiceAsync(acp, initialized, info, model, effort, cancellation).ConfigureAwait(false);
            }
            catch
            {
                _model = model; // the start itself failed: the next one has to apply the choice again
                _effort = effort;
                throw;
            }
            finally
            {
                _state.Update(ShowChoice);
            }
        }

        /// <summary>Each part on its own, so a refusal of one does not stop the other.</summary>
        private async Task ApplyChoiceAsync(AcpClient acp, AcpInitializeResult initialized, AcpSessionInfo info, string model, string effort, CancellationToken cancellation)
        {
            _model = _launch.ModelAppliedByConfig ? model : "";
            _effort = "";
            _startModel = info.CurrentModelId;
            _ownEfforts.Clear();
            NoteOwnEffort(info);
            _state.Update(state =>
            {
                state.Version = initialized.AgentVersion ?? state.Version;
                state.HasLimits = acp.SupportsQuota;
                ShowOffer(state);
                ShowChoice(state);
            });
            if (!_launch.SessionModelIdsDiffer && info.Models.Length > 0)
                _options.RememberModels?.Invoke(info.Models);

            try
            {
                await ApplyModelAsync(acp, model, cancellation).ConfigureAwait(false);
            }
            catch (JsonRpcException ex)
            {
                // Choosing a model over ACP is unstable and not every engine has it: stay on the engine's model and say so.
                _log?.Invoke("set-model-failed", new { wanted = model, ex.Message });
                _sink.Notice(Loc.F("The engine did not accept the model choice “{0}”, the default model is used.", model));
            }

            try
            {
                if (effort.Length > 0 && !Offers(_session, effort))
                {
                    _log?.Invoke("set-effort-not-offered", new { wanted = effort });
                    _sink.Notice(Loc.F("The engine did not accept the reasoning effort “{0}”, the default one is used.", effort));
                }
                else
                {
                    await ApplyEffortAsync(acp, effort, cancellation).ConfigureAwait(false);
                }
            }
            catch (JsonRpcException ex)
            {
                _log?.Invoke("set-effort-failed", new { wanted = effort, ex.Message });
                _sink.Notice(Loc.F("The engine did not accept the reasoning effort “{0}”, the default one is used.", effort));
            }
        }

        private static bool Offers(AcpSessionInfo session, string effort) => session != null && session.Efforts.Any(e => e.Id == effort);

        /// <summary>What the session has now for its model is the engine's own effort, as long as none of ours is in force.</summary>
        private void NoteOwnEffort(AcpSessionInfo session)
        {
            if (session?.CurrentEffortId != null)
                _ownEfforts[session.CurrentModelId ?? ""] = session.CurrentEffortId;
        }

        /// <summary>
        /// Puts the model in force. "" is the model the session started with. false: it cannot be done in the running engine (the launch has
        /// the model, or there is nothing to go back to). A refusal is a <see cref="JsonRpcException"/>; the model in force stays as it was.
        /// </summary>
        private async Task<bool> ApplyModelAsync(AcpClient acp, string model, CancellationToken cancellation)
        {
            if (model == _model)
                return true;
            var target = model.Length > 0 ? model : _startModel;
            var session = _session;
            if (_launch.ModelAppliedByConfig || target == null || session == null)
                return false;

            if (session.CurrentModelId != target)
            {
                if (session.ModelOptionId != null)
                {
                    var options = await acp.SetOptionAsync(session.SessionId, session.ModelOptionId, target, cancellation).ConfigureAwait(false);
                    Accept(s => s.CurrentModelId = target, options);
                    ReleaseEffortTheEngineDropped();
                }
                else
                {
                    await acp.SetModelAsync(session.SessionId, target, cancellation).ConfigureAwait(false);
                    Accept(s => s.CurrentModelId = target, null);
                }
            }
            _model = model;
            return true;
        }

        /// <summary>
        /// The answer to a model change lists the efforts of the new model and the one in force. When it is not the one we set, it is the engine's own
        /// for this model. The engine that answers only with the older <c>set_model</c> tells nothing here.
        /// </summary>
        private void ReleaseEffortTheEngineDropped()
        {
            var session = _session;
            if (_effort.Length == 0 || session.CurrentEffortId != _effort)
            {
                NoteOwnEffort(session);
                _effort = "";
            }
        }

        /// <summary>
        /// Puts the effort in force; one the current list does not have counts as "". "" is the value the engine had for this model by itself.
        /// false: that value is not known (an effort of ours came over from another model). A refusal is a <see cref="JsonRpcException"/>.
        /// </summary>
        private async Task<bool> ApplyEffortAsync(AcpClient acp, string effort, CancellationToken cancellation)
        {
            var session = _session;
            if (session == null)
                return false;
            if (session.EffortOptionId == null)
            {
                _effort = ""; // nothing to set on this engine
                return true;
            }
            if (effort.Length > 0 && !Offers(session, effort))
                effort = "";

            var target = effort;
            if (effort.Length == 0)
            {
                if (_effort.Length == 0)
                    return true;
                if (!_ownEfforts.TryGetValue(session.CurrentModelId ?? "", out target))
                    return false;
            }
            if (target != session.CurrentEffortId)
                Accept(null, await acp.SetOptionAsync(session.SessionId, session.EffortOptionId, target, cancellation).ConfigureAwait(false));
            _effort = effort;
            return true;
        }

        public async Task<bool> ChooseAsync(string modelId, string effortId, CancellationToken cancellation)
        {
            var model = Clean(modelId);
            var effort = Clean(effortId);
            AcpClient acp;
            lock (_gate)
                acp = _ready && _engine != null && !_engine.HasExited ? _acp : null;

            if (acp == null)
            {
                if (model != _model && _launch.ModelAppliedByConfig)
                    return false; // only a new start takes it
                _model = model;
                _effort = effort;
                _log?.Invoke("engine-choice", new { model, effort });
                _state.Update(ShowChoice);
                return true;
            }

            try
            {
                return await ApplyModelAsync(acp, model, cancellation).ConfigureAwait(false)
                    && await ApplyEffortAsync(acp, effort, cancellation).ConfigureAwait(false);
            }
            catch (JsonRpcException ex) when (ex.Code == RpcCodes.MethodNotFound)
            {
                _log?.Invoke("engine-choice-unknown", new { model, effort, ex.Message });
                return false; // this engine cannot change it while it runs
            }
            catch (JsonRpcException ex)
            {
                _log?.Invoke("engine-choice-failed", new { model, effort, ex.Message });
                throw new AgentException(Loc.F("The engine did not accept the model choice: {0}", AcpClient.Describe(ex)), false, ex);
            }
            catch (PeerClosedException ex)
            {
                _log?.Invoke("engine-choice-late", ex.Message); // the engine is gone; the next message starts it with this choice
                _model = model;
                _effort = effort;
                return true;
            }
            finally
            {
                _state.Update(ShowChoice);
            }
        }

        public async Task RefreshLimitsAsync(CancellationToken cancellation)
        {
            AcpClient acp;
            lock (_gate)
            {
                acp = _ready ? _acp : null;
                if (acp == null || !acp.SupportsQuota || DateTime.UtcNow - _limitsAsked < LimitsPause)
                    return;
                _limitsAsked = DateTime.UtcNow;
            }
            try
            {
                using (var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
                {
                    limit.CancelAfter(LimitsTimeout);
                    var limits = await acp.QuotaStatusAsync(limit.Token).ConfigureAwait(false);
                    if (limits != null)
                        OnQuota(acp, limits);
                }
            }
            catch (Exception ex) when (ex is JsonRpcException || ex is IOException || ex is OperationCanceledException)
            {
                _log?.Invoke("engine-limits-failed", ex.Message); // the earlier limits stay
            }
        }

        private void RefreshLimitsWhenOld()
        {
            var at = State.LimitsAt;
            if (at == null || DateTime.UtcNow - at > LimitsAge)
                _ = RefreshLimitsAsync(CancellationToken.None);
        }

        private void OnQuota(AcpClient acp, IReadOnlyList<EngineLimit> limits)
        {
            lock (_gate)
            {
                if (!ReferenceEquals(_acp, acp))
                    return; // news of an engine that was stopped
            }
            _state.Update(state =>
            {
                state.HasLimits = true;
                state.Limits = limits;
                state.LimitsAt = DateTime.UtcNow;
            });
        }

        /// <summary>
        /// The engine asked for a sign-in: run the engine's own flow (ACP <c>authenticate</c>, usually a login page in the browser) and let the
        /// caller retry. Methods that need a console are not run from a chat start: the settings window does that (<see cref="EngineSignIn"/>).
        /// </summary>
        private async Task SignInAsync(AcpClient acp, AcpInitializeResult initialized, JsonRpcException cause, bool allowed, CancellationToken cancellation)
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

            if (!allowed)
                throw new AgentException(Loc.F("{0} needs you to sign in first. Open the chat settings, choose this engine and press Sign in.", name), true, cause);

            _log?.Invoke("engine-auth", new { method.Id, method.Name });
            _sink.Notice(Loc.F("Signing in to {0}: finish the sign-in in the browser tab or window that the engine opened.", name));
            using (var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            {
                limit.CancelAfter(SignInTimeout);
                WaitingForUser?.Invoke(true);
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
                finally
                {
                    WaitingForUser?.Invoke(false);
                }
            }
        }

        /// <summary>How long a sign-in started by the engine may take (the user has to finish it in the browser).</summary>
        public static TimeSpan SignInTimeout { get; set; } = TimeSpan.FromMinutes(5);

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
                case AcpUpdateKind.ConfigOptions:
                    string current;
                    lock (_gate)
                        current = _sessionId;
                    if (current != null && current == sessionId)
                        Accept(null, update.ConfigOptions);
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
