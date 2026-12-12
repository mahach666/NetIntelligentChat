using NetIntelligentChat.Core.Chat;
using System;
using System.Collections.Generic;
using System.Linq;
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
                },
                ["clientInfo"] = new JObject { ["name"] = clientName, ["title"] = clientName, ["version"] = clientVersion },
            }, cancellation).ConfigureAwait(false);

            return new AcpInitializeResult
            {
                ProtocolVersion = (int?)result["protocolVersion"] ?? ProtocolVersion,
                AgentName = (string)result["agentInfo"]?["name"],
                AgentVersion = (string)result["agentInfo"]?["version"],
                AuthMethods = (result["authMethods"] as JArray)?.Select(m => (string)m["id"]).Where(id => id != null).ToArray() ?? new string[0],
            };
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

            var models = result["models"];
            return new AcpSessionInfo
            {
                SessionId = sessionId,
                CurrentModelId = (string)models?["currentModelId"],
                Models = (models?["availableModels"] as JArray)?
                    .Select(m => new AcpModelChoice { Id = (string)(m["modelId"] ?? m["id"]), Name = (string)m["name"] })
                    .Where(m => m.Id != null).ToArray() ?? new AcpModelChoice[0],
            };
        }

        /// <summary>Model selection (the unstable ACP method session/set_model). Not all engines know it.</summary>
        public Task SetModelAsync(string sessionId, string modelId, CancellationToken cancellation) =>
            _peer.SendRequestAsync("session/set_model", new JObject { ["sessionId"] = sessionId, ["modelId"] = modelId }, cancellation);

        /// <summary>One turn: returns stopReason (end_turn, max_tokens, max_turn_requests, refusal, cancelled).</summary>
        public async Task<string> PromptAsync(string sessionId, string text, CancellationToken cancellation)
        {
            var result = await _peer.SendRequestAsync("session/prompt", new JObject
            {
                ["sessionId"] = sessionId,
                ["prompt"] = new JArray(new JObject { ["type"] = "text", ["text"] = text }),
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
