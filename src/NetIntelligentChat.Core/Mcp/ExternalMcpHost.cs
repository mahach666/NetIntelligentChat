using System;
using NetIntelligentChat.Core.Settings;

namespace NetIntelligentChat.Core.Mcp
{
    /// <summary>
    /// Owns the chat's loopback MCP endpoint for external agents: applies the <see cref="ChatSettings.ExternalMcp"/> setting (on or off and
    /// the port) to a <see cref="McpHttpServer"/>, restarts the listener only when the chosen state changes and remembers the last start error.
    /// </summary>
    internal sealed class ExternalMcpHost : IDisposable
    {
        private readonly McpHttpServer _server;
        private readonly Action<string, object> _log;
        private readonly object _gate = new object();
        private bool _applied;
        private bool _enabled;
        private int _port;
        private string _error;

        public ExternalMcpHost(IMcpToolProvider tools, string name, string version, string instructions, Action<string, object> log)
        {
            _log = log;
            _server = new McpHttpServer(tools, name, version, instructions, log);
        }

        /// <summary>The endpoint when the server is running, otherwise null.</summary>
        public string Endpoint
        {
            get
            {
                lock (_gate)
                    return _enabled && _error == null && _server.IsRunning ? _server.Endpoint : null;
            }
        }

        /// <summary>Why the server could not start, or null when there is no error.</summary>
        public string Error
        {
            get
            {
                lock (_gate)
                    return _error;
            }
        }

        /// <summary>Applies the saved setting: on with its port, or off.</summary>
        public void Apply(ExternalMcpSettings settings)
        {
            Apply(settings != null && settings.Enabled, settings == null ? ExternalMcpSettings.DefaultPort : ExternalMcpSettings.NormalizePort(settings.Port));
        }

        /// <summary>Applies the chosen state; a failure is kept in <see cref="Error"/> and never thrown.</summary>
        public void Apply(bool enabled, int port)
        {
            port = ExternalMcpSettings.NormalizePort(port);
            lock (_gate)
            {
                if (_applied && _enabled == enabled && _port == port)
                {
                    if (!enabled || (_error == null && _server.IsRunning))
                        return;
                }
                _applied = true;
                _enabled = enabled;
                _port = port;
                _error = null;
                try
                {
                    if (enabled)
                    {
                        _server.Stop();
                        _server.Start(port);
                    }
                    else
                    {
                        _server.Stop();
                    }
                }
                catch (Exception ex)
                {
                    _error = ex.Message;
                    _log?.Invoke("external-mcp-start-failed", new { port, error = ex.Message });
                    try
                    {
                        _server.Stop();
                    }
                    catch (Exception)
                    {
                    }
                }
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                _enabled = false;
                _server.Dispose();
            }
        }
    }
}
