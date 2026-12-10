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
    /// Ретранслятор моста: MCP по stdio от агента переправляется в канал к приложению и обратно.
    /// Если канал закрылся (клиент закрыт, модуль выгружен), висящие и все следующие запросы получают понятную ошибку
    /// <see cref="RpcCodes.HostClosed"/>. Процесс моста при этом не падает: агент должен показать пользователю причину,
    /// а не «MCP-сервер упал».
    /// </summary>
    public sealed class BridgeRelay
    {
        public const string ClosedMessage =
            "Приложение закрыто или чат в нём выгружен: инструменты приложения недоступны. Откройте приложение и начните новый чат.";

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

        /// <summary>Работает, пока агент не закроет свой stdout (то есть наш stdin).</summary>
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
                        continue; // ответ на этот запрос уже отправил OnHostLost
                    }
                }
                if (isRequest)
                    WriteClosedError(id);
            }

            // Агент закончил: дальше ждать клиента незачем.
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
                        // Не JSON: всё равно отдаём агенту как есть.
                    }
                    WriteToAgent(line);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException)
            {
                // Канал оборван.
            }
            OnHostLost();
        }

        private void OnHostLost()
        {
            if (_hostLost)
                return;
            _hostLost = true;
            _log?.Invoke("канал к приложению закрыт");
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
                    // Агент закрыл stdout: отвечать некому.
                }
            }
        }
    }
}
