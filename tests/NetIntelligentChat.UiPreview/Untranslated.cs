using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace NetIntelligentChat.UiPreview
{
    /// <summary>
    /// Collects the texts of a window (captions, tooltips, names for screen readers, list items) and finds the ones that stayed in English
    /// in a translated interface: a phrase that is identical to the English window is a text nobody translated.
    /// The user's data (chat titles and projects of the sample) is not part of the check: it is passed in <c>data</c>.
    /// </summary>
    internal static class Untranslated
    {
        // Two words of three or more letters separated by a space: a phrase, not a name, a number or an identifier.
        private static readonly Regex Phrase = new Regex(@"\p{L}{3,}\s+\p{L}{3,}", RegexOptions.Compiled);

        public static List<KeyValuePair<string, string>> Texts(DependencyObject root)
        {
            var found = new List<KeyValuePair<string, string>>();
            Walk(root, new HashSet<DependencyObject>(), found, "");
            return found;
        }

        /// <summary>The phrases of the translated window that are the same as in the English one, with the place where each was found.</summary>
        public static List<string> Unchanged(IEnumerable<KeyValuePair<string, string>> english, IEnumerable<KeyValuePair<string, string>> translated, ISet<string> data)
        {
            var known = new HashSet<string>(english.Select(pair => pair.Value));
            return translated
                .Where(pair => Phrase.IsMatch(pair.Value) && known.Contains(pair.Value) && !data.Any(d => pair.Value.Contains(d)))
                .Select(pair => pair.Key + ": " + (pair.Value.Length > 120 ? pair.Value.Substring(0, 120) + "…" : pair.Value.Replace('\n', ' ')))
                .Distinct()
                .ToList();
        }

        private static void Add(string text, string where, List<KeyValuePair<string, string>> found)
        {
            if (!string.IsNullOrWhiteSpace(text))
                found.Add(new KeyValuePair<string, string>(where, text.Trim()));
        }

        private static void Walk(object node, HashSet<DependencyObject> seen, List<KeyValuePair<string, string>> found, string path)
        {
            if (node is string text)
            {
                Add(text, path, found);
                return;
            }
            var element = node as DependencyObject;
            if (element == null || !seen.Add(element))
                return;

            var name = element.GetType().Name + (element is FrameworkElement fe && !string.IsNullOrEmpty(fe.Name) ? "#" + fe.Name : "");
            var here = path.Length == 0 ? name : path + "/" + name;

            Add(AutomationProperties.GetName(element), here + " [AutomationName]", found);
            if (element is TextBlock block)
                Add(block.Text, here, found);
            if (element is HeaderedContentControl headered && headered.Header is string header)
                Add(header, here + " [Header]", found);
            if (element is ContentControl control && control.Content is string content)
                Add(content, here, found);
            if (element is FrameworkElement frame && frame.ToolTip != null)
            {
                if (frame.ToolTip is string tip)
                    Add(tip, here + " [ToolTip]", found);
                else if (frame.ToolTip is ToolTip tooltip)
                    Walk(tooltip.Content, seen, found, here + " [ToolTip]");
                else
                    Walk(frame.ToolTip, seen, found, here + " [ToolTip]");
            }
            if (element is ItemsControl items)
            {
                foreach (var item in items.Items)
                {
                    if (item is string itemText)
                        Add(itemText, here + " [item]", found);
                    else if (item is KeyValuePair<string, string> pair)
                        Add(pair.Value, here + " [item]", found);
                    else if (item is DependencyObject)
                        Walk(item, seen, found, here);
                }
            }
            if (element is Popup popup && popup.Child != null)
                Walk(popup.Child, seen, found, here + " [Popup]");

            foreach (var child in LogicalTreeHelper.GetChildren(element))
                Walk(child, seen, found, here);
            if (element is Visual || element is System.Windows.Media.Media3D.Visual3D)
            {
                for (var i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
                    Walk(VisualTreeHelper.GetChild(element, i), seen, found, here);
            }
        }
    }
}
