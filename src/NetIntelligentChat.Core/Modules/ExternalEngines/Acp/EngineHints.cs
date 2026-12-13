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

        /// <summary>The advice that fits the text the program printed (empty: none).</summary>
        public static string For(string output)
        {
            if (string.IsNullOrEmpty(output))
                return "";
            if (OpenCodeVersion.IsMatch(output))
                return Loc.T("OpenCode 2 is needed (the chat writes its configuration for version 2): download the Windows build from opencode.ai/v2/docs. The npm package opencode-ai is version 1.");
            if (GooseProvider.IsMatch(output))
                return Loc.T("Goose needs a provider and a model: type them as provider/model in the Model field (for example openai/gpt-4o-mini) and add the provider's key (for example OPENAI_API_KEY) to the environment variables. The chat does not read the settings made by goose configure.");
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
