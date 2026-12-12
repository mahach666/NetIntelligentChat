using NetIntelligentChat.Core.Host;

namespace NetIntelligentChat.Core.Modules
{
    /// <summary>
    /// Module "Accounts": lets the user connect a model provider by signing in to their account (OAuth in the browser) instead of pasting an API key.
    /// It adds the sign-in button next to the key field in the settings. The module only marks the capability; the flows are in <c>Core.Accounts</c>.
    /// A host that does not want a browser flow in its chat simply does not add it.
    /// </summary>
    public sealed class AccountsModule : IChatModule
    {
        public string Id => ModuleIds.Accounts;
    }
}
