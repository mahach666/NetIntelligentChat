using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace NetIntelligentChat.Core.Rpc
{
    /// <summary>Другая сторона закрыла поток (процесс движка завершился, канал оборван).</summary>
    public sealed class PeerClosedException : IOException
    {
        public PeerClosedException(string message) : base(message)
        {
        }
    }

    /// <summary>
    /// Двусторонний обмен JSON-RPC 2.0 по строкам: одна строка = одно сообщение.
    /// Используется и клиентом ACP (поток движка), и хостом MCP (канал моста).
    /// Уведомления обрабатываются по порядку в потоке чтения, запросы от другой стороны — каждый в своей задаче.
    /// </summary>
    public sealed class JsonRpcPeer : IDisposable
    {
        private readonly TextReader _input;
        private readonly TextWriter _output;
        private readonly object _writeGate = new object();
        private readonly ConcurrentDictionary<string, TaskCompletionSource<JToken>> _pending = new ConcurrentDictionary<string, TaskCompletionSource<JToken>>();
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();
        private long _lastId;
        private int _closed;
        private Task _loop;

        public JsonRpcPeer(TextReader input, TextWriter output)
        {
            _input = input ?? throw new ArgumentNullException(nameof(input));
            _output = output ?? throw new ArgumentNullException(nameof(output));
        }

        /// <summary>Входящий запрос: метод и параметры, результат или JsonRpcException с кодом ошибки.</summary>
        public Func<string, JToken, Task<JToken>> OnRequest { get; set; }

        /// <summary>Входящее уведомление. Вызывается в потоке чтения, поэтому должно быть быстрым.</summary>
        public Action<string, JToken> OnNotification { get; set; }

        /// <summary>Строка, которая не JSON (движки иногда пишут в stdout лишнее). Только для журнала.</summary>
        public Action<string> OnNoise { get; set; }

        /// <summary>Завершается, когда поток закрыт другой стороной или прочитать его не удалось.</summary>
        public Task Completion => _loop ?? Task.CompletedTask;

        public bool IsClosed => Volatile.Read(ref _closed) == 1;

        public void Start()
        {
            if (_loop != null)
                throw new InvalidOperationException("Обмен уже запущен");
            _loop = Task.Run(ReadLoopAsync);
        }

        public async Task<JToken> SendRequestAsync(string method, JToken parameters = null, CancellationToken cancellation = default)
        {
            if (IsClosed)
                throw new PeerClosedException("Соединение закрыто");
            var id = Interlocked.Increment(ref _lastId);
            var key = JsonRpc.Key(new JValue(id));
            var tcs = new TaskCompletionSource<JToken>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[key] = tcs;
            using (cancellation.Register(() =>
            {
                if (_pending.TryRemove(key, out var removed))
                    removed.TrySetCanceled(cancellation);
            }))
            {
                try
                {
                    Write(JsonRpc.Request(id, method, parameters));
                }
                catch
                {
                    _pending.TryRemove(key, out _);
                    throw;
                }
                return await tcs.Task.ConfigureAwait(false);
            }
        }

        public void SendNotification(string method, JToken parameters = null) => Write(JsonRpc.Notification(method, parameters));

        public void SendRaw(JObject message) => Write(message);

        private void Write(JObject message)
        {
            var line = message.ToString(Formatting.None);
            lock (_writeGate)
            {
                try
                {
                    _output.Write(line);
                    _output.Write('\n');
                    _output.Flush();
                }
                catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException)
                {
                    throw new PeerClosedException("Соединение закрыто: " + ex.Message);
                }
            }
        }

        private async Task ReadLoopAsync()
        {
            try
            {
                string line;
                while (!_stop.IsCancellationRequested && (line = await _input.ReadLineAsync().ConfigureAwait(false)) != null)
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
                        OnNoise?.Invoke(line);
                        continue;
                    }
                    Dispatch(message);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException || ex is OperationCanceledException)
            {
                // Поток закрыт: обычное завершение.
            }
            finally
            {
                Interlocked.Exchange(ref _closed, 1);
                var gone = new PeerClosedException("Соединение закрыто другой стороной");
                foreach (var key in _pending.Keys)
                {
                    if (_pending.TryRemove(key, out var tcs))
                        tcs.TrySetException(gone);
                }
            }
        }

        private void Dispatch(JObject message)
        {
            if (JsonRpc.IsResponse(message))
            {
                if (_pending.TryRemove(JsonRpc.Key(message["id"]), out var tcs))
                {
                    var error = message["error"];
                    if (error != null && error.Type != JTokenType.Null)
                        tcs.TrySetException(JsonRpcException.FromError(error));
                    else
                        tcs.TrySetResult(message["result"] ?? new JObject());
                }
                return;
            }

            var method = (string)message["method"];
            if (method == null)
                return;

            if (JsonRpc.IsRequest(message))
            {
                var id = message["id"].DeepClone();
                var parameters = message["params"];
                _ = Task.Run(() => AnswerAsync(id, method, parameters));
                return;
            }

            try
            {
                OnNotification?.Invoke(method, message["params"]);
            }
            catch (Exception ex)
            {
                OnNoise?.Invoke("Ошибка обработчика уведомления " + method + ": " + ex.Message);
            }
        }

        private async Task AnswerAsync(JToken id, string method, JToken parameters)
        {
            JObject reply;
            try
            {
                var handler = OnRequest;
                if (handler == null)
                {
                    reply = JsonRpc.Error(id, RpcCodes.MethodNotFound, "Method not found: " + method);
                }
                else
                {
                    var result = await handler(method, parameters).ConfigureAwait(false);
                    reply = JsonRpc.Result(id, result);
                }
            }
            catch (JsonRpcException ex)
            {
                reply = JsonRpc.Error(id, ex.Code, ex.Message, ex.Data);
            }
            catch (Exception ex)
            {
                reply = JsonRpc.Error(id, RpcCodes.InternalError, ex.GetType().Name + ": " + ex.Message);
            }

            try
            {
                Write(reply);
            }
            catch (PeerClosedException)
            {
                // Ответить уже некому.
            }
        }

        public void Dispose()
        {
            _stop.Cancel();
            Interlocked.Exchange(ref _closed, 1);
            foreach (var key in _pending.Keys)
            {
                if (_pending.TryRemove(key, out var tcs))
                    tcs.TrySetException(new PeerClosedException("Соединение закрыто"));
            }
        }
    }
}
