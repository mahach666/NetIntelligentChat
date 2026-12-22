using System.Text.RegularExpressions;
using NetIntelligentChat.Core.Localization;

namespace NetIntelligentChat.Core.Acp
{
    /// <summary>
    /// Plain-language advice for start failures that real programs were seen to produce: the program's own message is accurate but does not say what the person
    /// has to do. The advice is added after the program's text, never instead of it.
    /// </summary>
    public static class EngineHints
    {
        private static readonly Regex OpenCodeVersion = new Regex(@"OpenCode V1|run opencode2", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex GooseProvider = new Regex(@"GOOSE_PROVIDER|GOOSE_MODEL", RegexOptions.Compiled);
        private static readonly Regex OldClaude = new Regex(@"unknown option '--(restricted|setting-sources|tools|system-prompt-file|no-chrome|permission-prompt-tool|strict-mcp-config|no-session-persistence)", RegexOptions.Compiled);
        private static readonly Regex CertificateChain = new Regex(@"SELF_SIGNED_CERT_IN_CHAIN|DEPTH_ZERO_SELF_SIGNED_CERT|UNABLE_TO_VERIFY_LEAF_SIGNATURE|UNABLE_TO_GET_ISSUER_CERT|self[- ]signed certificate|unable to verify the first certificate", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        /// <summary>The text is a TLS certificate error (what a program prints when an antivirus or a proxy replaces the certificates).</summary>
        public static bool IsCertificateError(string text) => !string.IsNullOrEmpty(text) && CertificateChain.IsMatch(text);

        /// <summary>The advice that fits the text the program printed (empty: none).</summary>
        public static string For(string output)
        {
            if (string.IsNullOrEmpty(output))
                return "";
            if (OpenCodeVersion.IsMatch(output))
                return Loc.T("OpenCode 2 is needed (the chat writes its configuration for version 2): download the Windows build from opencode.ai/v2/docs. The npm package opencode-ai is version 1.");
            if (GooseProvider.IsMatch(output))
                return Loc.T("Goose needs a provider and a model: type them as provider/model in the Model field (for example openai/gpt-4o-mini) and add the provider's key (for example OPENAI_API_KEY) to the environment variables. The chat does not read the settings made by goose configure.");
            if (OldClaude.IsMatch(output))
                return Loc.T("The installed claude program is too old for the chat. Update it: run claude update in a terminal, or press Install in the chat settings.");
            if (CertificateChain.IsMatch(output))
                return Loc.T("The program does not trust the certificate it was given. An antivirus or a company proxy that replaces the certificates of secure connections is the usual cause: Node.js, which runs the program, ignores the Windows certificate store. It uses the store when NODE_USE_SYSTEM_CA=1 is set (the chat sets it for the programs it starts, unless the environment variables of the program say otherwise), which works with Node.js 22.19 or newer (24 is fine): update Node.js, or add NODE_EXTRA_CA_CERTS (the path to the root certificate in PEM format) to the environment variables of the program.");
            return "";
        }

        /// <summary>The text followed by the advice on a new line, when there is advice.</summary>
        public static string Add(string message, string output)
        {
            var hint = For((message ?? "") + "\n" + (output ?? ""));
            return hint.Length == 0 ? message : message + "\n" + hint;
        }
    }
}
