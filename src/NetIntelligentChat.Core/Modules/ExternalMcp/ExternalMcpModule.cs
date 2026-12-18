using NetIntelligentChat.Core.Host;

namespace NetIntelligentChat.Core.Modules
{
    /// <summary>
    /// The External MCP module: the chat's tools are available to external MCP agents over a loopback HTTP endpoint when the user turns
    /// the server on in the settings. Off by default; every call goes through the application's tool provider, so the access mode and
    /// the confirmation cards stay in force.
    /// </summary>
    public sealed class ExternalMcpModule : IChatModule
    {
        public string Id => ModuleIds.ExternalMcp;
    }
}
