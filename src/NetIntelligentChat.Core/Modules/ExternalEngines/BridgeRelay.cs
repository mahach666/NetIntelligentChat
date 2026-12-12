using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Rpc;

namespace NetIntelligentChat.Core.Mcp
{
    /// <summary>
    /// The bridge relay: MCP over stdio from the agent is forwarded into the channel to the application and back.
    /// If the channel closed (the host was closed, the module unloaded), pending and all following requests get a clear error
    /// <see cref="RpcCodes.HostClosed"/>. The bridge process does not crash: the agent must show the user the reason,
    /// not "the MCP server crashed".
    /// </summary>
    public sealed class BridgeRelay
    {
        public const string ClosedMessage =
            "The application is closed or the chat in it is unloaded: the application's tools are unavailable. Open the application and start a new chat.";

        private readonly TextReader _agentInput;
        private readonly TextWriter _agentOutput;
        private readonly TextReader _hostInput;
        private readonly TextWriter _hostOutput;
        private readonly Action<string> _log;
        private readonly object _agentGate = new object();
        private readonly object _hostGate = new object();
        private readonly ConcurrentDictionary<string, JToken> _pending = new ConcurrentDictionary<string, JToken>();
        private volatile bool _hostLost;

        public BridgeRelay(TextReader agentInput, TextWriter agentOutput, TextReader hostInput, TextWriter hostOutput, Action<string> log = null)
        {
            _agentInput = agentInput;
            _agentOutput = agentOutput;
            _hostInput = hostInput;
            _hostOutput = hostOutput;
            _log = log;
        }

        public bool HostLost => _hostLost;

        /// <summary>Runs until the agent closes its stdout (that is, our stdin).</summary>
        public async Task RunAsync()
        {
            var pump = Task.Run(PumpFromHostAsync);

            string line;
            while ((line = await _agentInput.ReadLineAsync().ConfigureAwait(false)) != null)
            {
                if (line.Length == 0)
                    continue;
                JObject message;
                try
                {
                    message = JObject.Parse(line);
                }
                catch (JsonException)
                {
                    continue;
                }

                var id = message["id"];
                var isRequest = id != null && id.Type != JTokenType.Null && message["method"] != null;
                if (!_hostLost)
                {
                    if (isRequest)
                        _pending[JsonRpc.Key(id)] = id;
                    try
                    {
                        WriteToHost(line);
                        continue;
                    }
                    catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException)
                    {
                        OnHostLost();
                        continue; // the answer to this request was already sent by OnHostLost
                    }
                }
                if (isRequest)
                    WriteClosedError(id);
            }

            // The agent finished: there is no point waiting for the client any more.
            _ = pump;
        }

        private void WriteToHost(string line)
        {
            lock (_hostGate)
            {
                _hostOutput.Write(line);
                _hostOutput.Write('\n');
                _hostOutput.Flush();
            }
        }

        private async Task PumpFromHostAsync()
        {
            try
            {
                string line;
                while ((line = await _hostInput.ReadLineAsync().ConfigureAwait(false)) != null)
                {
                    try
                    {
                        var id = JObject.Parse(line)["id"];
                        if (id != null && id.Type != JTokenType.Null)
                            _pending.TryRemove(JsonRpc.Key(id), out _);
                    }
                    catch (JsonException)
                    {
                        // Not JSON: pass it to the agent as is anyway.
                    }
                    WriteToAgent(line);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException)
            {
                // The channel is broken.
            }
            OnHostLost();
        }

        private void OnHostLost()
        {
            if (_hostLost)
                return;
            _hostLost = true;
            _log?.Invoke("the channel to the application is closed");
            foreach (var key in _pending.Keys)
            {
                if (_pending.TryRemove(key, out var id))
                    WriteClosedError(id);
            }
        }

        private void WriteClosedError(JToken id) =>
            WriteToAgent(JsonRpc.Error(id, RpcCodes.HostClosed, ClosedMessage).ToString(Formatting.None));

        private void WriteToAgent(string line)
        {
            lock (_agentGate)
            {
                try
                {
                    _agentOutput.Write(line);
                    _agentOutput.Write('\n');
                    _agentOutput.Flush();
                }
                catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException)
                {
                    // The agent closed stdout: there is nobody to answer.
                }
            }
        }
    }
}
