using System;
using System.IO;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NetIntelligentChat.Core.Mcp;

namespace NetIntelligentChat.Wpf.Modules
{
    /// <summary>
    /// A named pipe for external engines: the application's MCP server is available to the nic-bridge.exe bridge.
    /// Access to the pipe is only for the current Windows user (ACL) and only with the session secret that is issued when the engine starts.
    /// Raised lazily: the built-in agent does not need the pipe.
    /// </summary>
    internal sealed class PipeHost : IDisposable
    {
        private const int MaxSessions = 4;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        private readonly McpServer _server;
        private readonly IMcpToolProvider _tools;
        private readonly SessionSecrets _secrets;
        private readonly Action<string, object> _log;
        private readonly CancellationTokenSource _stop = new CancellationTokenSource();
        private readonly object _gate = new object();
        private bool _started;

        public PipeHost(McpServer server, IMcpToolProvider tools, SessionSecrets secrets, Action<string, object> log)
        {
            _server = server;
            _tools = tools;
            _secrets = secrets;
            _log = log;
            PipeName = "nic-mcp-" + Guid.NewGuid().ToString("N");
        }

        public string PipeName { get; }

        public void EnsureStarted()
        {
            lock (_gate)
            {
                if (_started)
                    return;
                _started = true;
            }
            new Thread(AcceptLoop) { IsBackground = true, Name = "NetIntelligentChat.Pipe" }.Start();
            _log?.Invoke("pipe-started", new { PipeName });
        }

        private void AcceptLoop()
        {
            var security = new PipeSecurity();
            using (var identity = WindowsIdentity.GetCurrent())
            {
                security.AddAccessRule(new PipeAccessRule(identity.User, PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance, AccessControlType.Allow));
            }

            while (!_stop.IsCancellationRequested)
            {
                NamedPipeServerStream pipe = null;
                try
                {
#if NETFRAMEWORK
                    pipe = new NamedPipeServerStream(PipeName, PipeDirection.InOut, MaxSessions, PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous, 65536, 65536, security);
#else
                    pipe = NamedPipeServerStreamAcl.Create(PipeName, PipeDirection.InOut, MaxSessions, PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous, 65536, 65536, security);
#endif
                    pipe.WaitForConnectionAsync(_stop.Token).GetAwaiter().GetResult();
                    var connected = pipe;
                    pipe = null;
                    Task.Run(() => RunSessionAsync(connected));
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    _log?.Invoke("pipe-accept-error", ex.GetType().Name + ": " + ex.Message);
                    Thread.Sleep(500);
                }
                finally
                {
                    pipe?.Dispose();
                }
            }
        }

        private async Task RunSessionAsync(NamedPipeServerStream pipe)
        {
            using (pipe)
            using (_stop.Token.Register(() =>
            {
                try
                {
                    pipe.Dispose();
                }
                catch (ObjectDisposedException)
                {
                }
            }))
            {
                try
                {
                    var reader = new StreamReader(pipe, Utf8);
                    var writer = new StreamWriter(pipe, Utf8) { AutoFlush = true, NewLine = "\n" };
                    await McpSession.RunAsync(reader, writer, _server, _tools, _secrets, _log, _stop.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException || ex is OperationCanceledException)
                {
                    // The bridge disconnected or the host is closing.
                }
            }
        }

        public void Dispose() => _stop.Cancel();
    }
}
