using System.Net;
using System.Text.RegularExpressions;

namespace NetIntelligentChat.Core.Tools
{
    /// <summary>A rough conversion of HTML into readable text for the model: no scripts, styles or markup, with paragraphs.</summary>
    public static class HtmlText
    {
        private static readonly Regex Comments = new Regex("<!--.*?-->", RegexOptions.Singleline | RegexOptions.Compiled);
        private static readonly Regex Hidden = new Regex("<(script|style|noscript|svg|head)\\b.*?</\\1\\s*>", RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex Breaks = new Regex("<\\s*(br|/p|/div|/li|/tr|/h[1-6]|/table|/ul|/ol|/section|/article|hr)\\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex Cells = new Regex("</t[dh]\\s*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex Tags = new Regex("<[^>]+>", RegexOptions.Compiled);
        private static readonly Regex Spaces = new Regex("[ \\u00a0]+", RegexOptions.Compiled);
        private static readonly Regex Newlines = new Regex("\\s*\\n\\s*(\\n\\s*)+", RegexOptions.Compiled);
        private static readonly Regex Title = new Regex("<title[^>]*>(.*?)</title\\s*>", RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);

        public static string TitleOf(string html)
        {
            var match = Title.Match(html ?? "");
            return match.Success ? Spaces.Replace(WebUtility.HtmlDecode(Tags.Replace(match.Groups[1].Value, "")), " ").Trim() : null;
        }

        public static string Convert(string html)
        {
            var text = Comments.Replace(html ?? "", "");
            text = Hidden.Replace(text, "");
            text = text.Replace('\t', ' '); // tabs from the source markup are ordinary spaces, and the "\t" below separates table cells
            text = Cells.Replace(text, "\t");
            text = Breaks.Replace(text, "\n");
            text = Tags.Replace(text, "");
            text = WebUtility.HtmlDecode(text);
            text = Spaces.Replace(text, " ");
            text = Regex.Replace(text, " ?\\n ?", "\n");
            text = Newlines.Replace(text, "\n\n");
            return text.Trim();
        }
    }
}
