using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.Mcp;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Rpc;

namespace NetIntelligentChat.Core.Acp
{
    /// <summary>What the ACP client does with the engine's events.</summary>
    public interface IAcpHandler
    {
        /// <summary>session/update. Called in the order received, must be fast.</summary>
        void OnUpdate(string sessionId, AcpUpdate update);

        /// <summary>session/request_permission: the engine asks for permission to call a tool.</summary>
        Task<AcpPermissionDecision> OnPermissionAsync(AcpPermissionRequest request, CancellationToken cancellation);
    }

    /// <summary>
    /// An Agent Client Protocol client (JSON-RPC over stdio). File operations and the terminal are not offered:
    /// the agent works only with the application's tools from MCP and the model's answers.
    /// </summary>
    public sealed class AcpClient
    {
        public const int ProtocolVersion = 1;

        private readonly JsonRpcPeer _peer;
        private readonly IAcpHandler _handler;
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();

        public AcpClient(JsonRpcPeer peer, IAcpHandler handler)
        {
            _peer = peer ?? throw new ArgumentNullException(nameof(peer));
            _handler = handler ?? throw new ArgumentNullException(nameof(handler));
            _peer.OnRequest = OnAgentRequestAsync;
            _peer.OnNotification = OnAgentNotification;
        }

        public async Task<AcpInitializeResult> InitializeAsync(string clientName, string clientVersion, CancellationToken cancellation)
        {
            var result = await _peer.SendRequestAsync("initialize", new JObject
            {
                ["protocolVersion"] = ProtocolVersion,
                ["clientCapabilities"] = new JObject
                {
                    ["fs"] = new JObject { ["readTextFile"] = false, ["writeTextFile"] = false },
                    ["terminal"] = false,
                    // The settings window can run a terminal sign-in (a console with the same program and the method's arguments).
                    ["auth"] = new JObject { ["terminal"] = true },
                },
                ["clientInfo"] = new JObject { ["name"] = clientName, ["title"] = clientName, ["version"] = clientVersion },
            }, cancellation).ConfigureAwait(false);

            SupportsImages = (bool?)result["agentCapabilities"]?["promptCapabilities"]?["image"] == true;
            SupportsQuota = (result["agentCapabilities"] as JObject)?["quota"] is JObject;
            var methods = ParseAuthMethods(result["authMethods"]);
            return new AcpInitializeResult
            {
                SupportsQuota = SupportsQuota,
                ProtocolVersion = (int?)result["protocolVersion"] ?? ProtocolVersion,
                AgentName = (string)result["agentInfo"]?["name"],
                AgentVersion = (string)result["agentInfo"]?["version"],
                AuthMethods = methods.Select(m => m.Id).ToArray(),
                AuthMethodDetails = methods,
            };
        }

        internal static AcpAuthMethod[] ParseAuthMethods(JToken token)
        {
            var list = new List<AcpAuthMethod>();
            foreach (var item in (token as JArray) ?? new JArray())
            {
                var id = (string)item?["id"];
                if (string.IsNullOrEmpty(id))
                    continue;
                var meta = item["_meta"] as JObject;
                var method = new AcpAuthMethod
                {
                    Id = id,
                    Name = (string)item["name"],
                    Description = (string)item["description"],
                    Type = (string)item["type"] ?? AcpAuthMethod.AgentType,
                    Args = (item["args"] as JArray)?.Select(a => (string)a).Where(a => a != null).ToArray() ?? new string[0],
                };
                if (item["env"] is JObject env)
                {
                    foreach (var property in env.Properties())
                        method.Env[property.Name] = (string)property.Value ?? "";
                }

                // Several engines (Copilot, Kimi) describe the console sign-in in _meta["terminal-auth"]: {command, args, env}. An engine that gave
                // no standard terminal type for it (Copilot) is treated as a terminal method with that command.
                if (meta?["terminal-auth"] is JObject terminal && !method.IsTerminal)
                {
                    var command = (string)terminal["command"];
                    if (!string.IsNullOrWhiteSpace(command))
                    {
                        method.Type = AcpAuthMethod.TerminalType;
                        method.Command = command;
                        method.Args = (terminal["args"] as JArray)?.Select(a => (string)a).Where(a => a != null).ToArray() ?? new string[0];
                        if (terminal["env"] is JObject terminalEnv)
                        {
                            foreach (var property in terminalEnv.Properties())
                                method.Env[property.Name] = (string)property.Value ?? "";
                        }
                    }
                }

                var text = (method.Name ?? "") + " " + (method.Description ?? "") + " " + method.Id;
                method.Variables = VariablePattern.Matches(method.Description ?? "").Cast<Match>().Select(m => m.Groups[1].Value).Distinct(StringComparer.Ordinal).ToArray();
                method.NeedsKey = !method.IsTerminal
                    && (meta?["api-key"] != null
                        || method.Variables.Length > 0
                        || KeyWords.IsMatch(text));
                list.Add(method);
            }
            return list.ToArray();
        }

        // Variable names in a method description: `OPENAI_API_KEY`, "the GEMINI_API_KEY variable".
        private static readonly Regex VariablePattern = new Regex(@"(?<![A-Za-z0-9_])([A-Z][A-Z0-9]*(?:_[A-Z0-9]+)+)(?![A-Za-z0-9_])", RegexOptions.Compiled);
        private static readonly Regex KeyWords = new Regex(@"api[\s_-]*key|vertex|gateway|access[\s_-]*token|environment variable", RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>true when a JSON-RPC error means that the engine wants the user to sign in first (code -32000, ACP "auth_required", or the usual wording).</summary>
        public static bool IsAuthRequired(JsonRpcException error)
        {
            if (error == null)
                return false;
            if (error.Code == AuthRequiredCode)
                return true;
            var text = error.Message ?? "";
            return text.IndexOf("auth_required", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("authentication required", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("not authenticated", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("please log in", StringComparison.OrdinalIgnoreCase) >= 0
                || text.IndexOf("please login", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public const int AuthRequiredCode = -32000;

        /// <summary>The error text with the reason the engine put into <c>data</c> ("details" or "message"): many engines answer "Internal error" and keep the cause there.</summary>
        public static string Describe(JsonRpcException error)
        {
            if (error == null)
                return "";
            var detail = DetailOf(error.Data as JToken, 0);
            if (string.IsNullOrWhiteSpace(detail) || (error.Message ?? "").IndexOf(detail, StringComparison.OrdinalIgnoreCase) >= 0)
                return error.Message ?? "";
            return (error.Message ?? "").TrimEnd('.', ' ') + ": " + detail.Trim();
        }

        private static readonly string[] DetailKeys = { "details", "message", "error", "reason", "cause", "description" };

        /// <summary>The readable reason inside the <c>data</c> of an error: a plain string, or the first of the usual keys (nested one level, e.g. <c>error.message</c>).</summary>
        private static string DetailOf(JToken data, int depth)
        {
            if (data == null || depth > 2)
                return null;
            if (data.Type == JTokenType.String)
                return (string)data;
            if (data is JObject obj)
            {
                foreach (var key in DetailKeys)
                {
                    var text = DetailOf(obj[key], depth + 1);
                    if (!string.IsNullOrWhiteSpace(text))
                        return text;
                }
            }
            return null;
        }

        public Task AuthenticateAsync(string methodId, CancellationToken cancellation) =>
            _peer.SendRequestAsync("authenticate", new JObject { ["methodId"] = methodId }, cancellation);

        public async Task<AcpSessionInfo> NewSessionAsync(string cwd, IEnumerable<AcpMcpServer> mcpServers, CancellationToken cancellation)
        {
            var result = await _peer.SendRequestAsync("session/new", new JObject
            {
                ["cwd"] = cwd,
                ["mcpServers"] = new JArray((mcpServers ?? Enumerable.Empty<AcpMcpServer>()).Select(s => s.ToJson())),
            }, cancellation).ConfigureAwait(false);

            var sessionId = (string)result["sessionId"];
            if (string.IsNullOrEmpty(sessionId))
                throw new JsonRpcException(RpcCodes.InternalError, "The engine did not return a session identifier");

            var models = result["models"] as JObject;
            var info = new AcpSessionInfo
            {
                SessionId = sessionId,
                CurrentModelId = AcpJson.Text(models?["currentModelId"]),
                Models = (models?["availableModels"] as JArray)?.OfType<JObject>()
                    .Select(m => new AcpModelChoice { Id = AcpJson.Text(m["modelId"]) ?? AcpJson.Text(m["id"]), Name = AcpJson.Text(m["name"]), Description = AcpJson.Text(m["description"]) })
                    .Where(m => m.Id != null).ToArray() ?? new AcpModelChoice[0],
            };
            ReadOptions(result["configOptions"], info);
            return info;
        }

        /// <summary>
        /// The session options an engine offers (stable ACP, <c>configOptions</c>): the models (when the older <c>models</c> list gave none) and the reasoning effort,
        /// which is the option of category "thought_level" and changes with the model. The list is always the full one, so what it no longer has is gone.
        /// A value of an unexpected type counts as absent.
        /// </summary>
        internal static void ReadOptions(JToken configOptions, AcpSessionInfo info)
        {
            if (!(configOptions is JArray list))
                return;

            var readModels = info.Models.Length == 0 || info.ModelOptionId != null;
            var modelFound = false;
            info.EffortOptionId = null;
            info.Efforts = new EngineChoice[0];
            info.CurrentEffortId = null;
            foreach (var option in list.OfType<JObject>())
            {
                if (!string.Equals(AcpJson.Text(option["type"]) ?? "select", "select", StringComparison.OrdinalIgnoreCase))
                    continue;

                if (readModels && !modelFound && IsOption(option, "model"))
                {
                    var choices = ReadChoices(option["options"]);
                    if (choices.Length == 0)
                        continue;
                    modelFound = true;
                    info.ModelOptionId = AcpJson.Text(option["id"]);
                    info.Models = choices;
                    info.CurrentModelId = AcpJson.Text(option["currentValue"]) ?? info.CurrentModelId;
                }
                else if (info.EffortOptionId == null && IsOption(option, "thought_level"))
                {
                    var choices = ReadChoices(option["options"]);
                    if (choices.Length == 0)
                        continue;
                    info.EffortOptionId = AcpJson.Text(option["id"]);
                    info.Efforts = choices.Select(c => new EngineChoice { Id = c.Id, Name = c.Name, Description = c.Description }).ToArray();
                    info.CurrentEffortId = AcpJson.Text(option["currentValue"]);
                }
            }
        }

        private static bool IsOption(JObject option, string kind) =>
            string.Equals(AcpJson.Text(option["category"]), kind, StringComparison.OrdinalIgnoreCase) || AcpJson.Text(option["id"]) == kind;

        /// <summary>The values of a select option, flat or in groups.</summary>
        private static AcpModelChoice[] ReadChoices(JToken options)
        {
            var choices = new List<AcpModelChoice>();
            foreach (var item in (options as JArray ?? new JArray()).OfType<JObject>())
            {
                if (item["options"] is JArray group)
                    choices.AddRange(group.OfType<JObject>().Select(Choice));
                else
                    choices.Add(Choice(item));
            }
            return choices.Where(c => !string.IsNullOrEmpty(c.Id)).ToArray();
        }

        private static AcpModelChoice Choice(JObject item) =>
            new AcpModelChoice { Id = AcpJson.Text(item["value"]), Name = AcpJson.Text(item["name"]), Description = AcpJson.Text(item["description"]) };

        /// <summary>Model selection (the unstable ACP method session/set_model). Not all engines know it.</summary>
        public Task SetModelAsync(string sessionId, string modelId, CancellationToken cancellation) =>
            _peer.SendRequestAsync("session/set_model", new JObject { ["sessionId"] = sessionId, ["modelId"] = modelId }, cancellation);

        /// <summary>Model selection the stable way: <c>session/set_config_option</c> for the session option that lists the models.</summary>
        public Task SetModelOptionAsync(string sessionId, string optionId, string modelId, CancellationToken cancellation) =>
            SetOptionAsync(sessionId, optionId, modelId, cancellation);

        /// <summary>
        /// Sets a session option. The answer is the full list of options, which may differ from the earlier one (the efforts of another model);
        /// null when the engine did not send it.
        /// </summary>
        public async Task<JToken> SetOptionAsync(string sessionId, string optionId, string value, CancellationToken cancellation)
        {
            var result = await _peer.SendRequestAsync("session/set_config_option", new JObject { ["sessionId"] = sessionId, ["configId"] = optionId, ["value"] = value }, cancellation).ConfigureAwait(false);
            return (result as JObject)?["configOptions"];
        }

        /// <summary>The engine advertised the unstable <c>quota</c> capability in <c>initialize</c>. Without it <c>quota/status</c> is not to be called.</summary>
        public bool SupportsQuota { get; private set; }

        /// <summary>The limits of the account (unstable <c>quota/status</c>); an empty list: the engine has no data; null: the answer was not a snapshot.</summary>
        public async Task<IReadOnlyList<EngineLimit>> QuotaStatusAsync(CancellationToken cancellation) =>
            AcpQuota.Read(await _peer.SendRequestAsync("quota/status", new JObject(), cancellation).ConfigureAwait(false));

        /// <summary>The engine sent a new snapshot of its limits (<c>quota/status_update</c>); called on the reading thread, must be fast.</summary>
        public Action<IReadOnlyList<EngineLimit>> OnQuota { get; set; }

        /// <summary>Chooses the model in the way the session offered its models.</summary>
        public Task SelectModelAsync(AcpSessionInfo session, string modelId, CancellationToken cancellation) =>
            string.IsNullOrEmpty(session.ModelOptionId)
                ? SetModelAsync(session.SessionId, modelId, cancellation)
                : SetModelOptionAsync(session.SessionId, session.ModelOptionId, modelId, cancellation);

        public bool SupportsImages { get; private set; }

        /// <summary>One turn: returns stopReason (end_turn, max_tokens, max_turn_requests, refusal, cancelled).</summary>

        public Task<string> PromptAsync(string sessionId, string text, CancellationToken cancellation) =>
            PromptAsync(sessionId, text, Array.Empty<ToolImage>(), cancellation);

        internal async Task<string> PromptAsync(string sessionId, string text, IReadOnlyList<ToolImage> images, CancellationToken cancellation)
        {
            var parts = new JArray(new JObject { ["type"] = "text", ["text"] = text });
            if (SupportsImages)
                foreach (var image in images)
                    parts.Add(new JObject { ["type"] = "image", ["mimeType"] = image.MimeType, ["data"] = Convert.ToBase64String(image.Data) });
            var result = await _peer.SendRequestAsync("session/prompt", new JObject
            {
                ["sessionId"] = sessionId,
                ["prompt"] = parts,
            }, cancellation).ConfigureAwait(false);
            return (string)result["stopReason"] ?? "end_turn";
        }

        public void Cancel(string sessionId)
        {
            try
            {
                _peer.SendNotification("session/cancel", new JObject { ["sessionId"] = sessionId });
            }
            catch (PeerClosedException)
            {
                // The engine has already ended.
            }
        }

        private void OnAgentNotification(string method, JToken parameters)
        {
            if (method == "quota/status_update" && SupportsQuota)
            {
                var limits = AcpQuota.Read(parameters);
                if (limits != null)
                    OnQuota?.Invoke(limits);
                return;
            }
            if (method != "session/update")
                return;
            _handler.OnUpdate((string)parameters?["sessionId"], AcpUpdateParser.Parse(parameters?["update"]));
        }

        private async Task<JToken> OnAgentRequestAsync(string method, JToken parameters)
        {
            if (method != "session/request_permission")
                throw new JsonRpcException(RpcCodes.MethodNotFound, "The method is not supported by this client: " + method);

            var toolCall = parameters?["toolCall"] as JObject ?? new JObject();
            var request = new AcpPermissionRequest
            {
                SessionId = (string)parameters?["sessionId"],
                ToolCallId = (string)toolCall["toolCallId"],
                Title = (string)toolCall["title"],
                Kind = (string)toolCall["kind"],
                RawInput = toolCall["rawInput"]?.ToString(Newtonsoft.Json.Formatting.None),
                Options = (parameters?["options"] as JArray)?
                    .Select(o => new AcpPermissionOption { OptionId = (string)o["optionId"], Name = (string)o["name"], Kind = (string)o["kind"] })
                    .ToArray() ?? new AcpPermissionOption[0],
            };

            AcpPermissionDecision decision;
            try
            {
                decision = await _handler.OnPermissionAsync(request, _stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                decision = AcpPermissionDecision.Cancel();
            }

            var outcome = decision?.OptionId == null
                ? new JObject { ["outcome"] = "cancelled" }
                : new JObject { ["outcome"] = "selected", ["optionId"] = decision.OptionId };
            return new JObject { ["outcome"] = outcome };
        }

        /// <summary>Cancels the pending user decisions (the engine gets outcome=cancelled).</summary>
        public void Shutdown() => _stop.Cancel();
    }
}
