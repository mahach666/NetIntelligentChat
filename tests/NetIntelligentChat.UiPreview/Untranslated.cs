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
    /// Ищет в окне русский текст, оставшийся в английском интерфейсе: надписи, подсказки, имена для программ чтения с экрана, пункты списков.
    /// Данные пользователя (названия чатов и проектов из образца) в проверку не входят: их передают в <c>data</c>.
    /// </summary>
    internal static class Untranslated
    {
        private static readonly Regex Cyrillic = new Regex("[А-Яа-яЁё]", RegexOptions.Compiled);

        public static List<string> Find(DependencyObject root, ISet<string> data)
        {
            var found = new List<string>();
            var seen = new HashSet<DependencyObject>();
            Walk(root, data, seen, found, "");
            return found.Distinct().ToList();
        }

        private static void Check(string text, string where, ISet<string> data, List<string> found)
        {
            if (string.IsNullOrEmpty(text) || !Cyrillic.IsMatch(text))
                return;
            if (data.Any(d => text.Contains(d)))
                return;
            found.Add(where + ": " + (text.Length > 120 ? text.Substring(0, 120) + "…" : text.Replace('\n', ' ')));
        }

        private static void Walk(object node, ISet<string> data, HashSet<DependencyObject> seen, List<string> found, string path)
        {
            if (node is string text)
            {
                Check(text, path, data, found);
                return;
            }
            var element = node as DependencyObject;
            if (element == null || !seen.Add(element))
                return;

            var name = element.GetType().Name + (element is FrameworkElement fe && !string.IsNullOrEmpty(fe.Name) ? "#" + fe.Name : "");
            var here = path.Length == 0 ? name : path + "/" + name;

            Check(AutomationProperties.GetName(element), here + " [AutomationName]", data, found);
            if (element is TextBlock block)
                Check(block.Text, here, data, found);
            if (element is HeaderedContentControl headered && headered.Header is string header)
                Check(header, here + " [Header]", data, found);
            if (element is ContentControl control && control.Content is string content)
                Check(content, here, data, found);
            if (element is FrameworkElement frame && frame.ToolTip != null)
            {
                if (frame.ToolTip is string tip)
                    Check(tip, here + " [ToolTip]", data, found);
                else if (frame.ToolTip is ToolTip tooltip)
                    Walk(tooltip.Content, data, seen, found, here + " [ToolTip]");
                else
                    Walk(frame.ToolTip, data, seen, found, here + " [ToolTip]");
            }
            if (element is ItemsControl items)
            {
                foreach (var item in items.Items)
                {
                    if (item is string itemText)
                        Check(itemText, here + " [item]", data, found);
                    else if (item is KeyValuePair<string, string> pair)
                        Check(pair.Value, here + " [item]", data, found);
                    else if (item is DependencyObject)
                        Walk(item, data, seen, found, here);
                }
            }
            if (element is Popup popup && popup.Child != null)
                Walk(popup.Child, data, seen, found, here + " [Popup]");

            foreach (var child in LogicalTreeHelper.GetChildren(element))
                Walk(child, data, seen, found, here);
            if (element is Visual || element is System.Windows.Media.Media3D.Visual3D)
            {
                for (var i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
                    Walk(VisualTreeHelper.GetChild(element, i), data, seen, found, here);
            }
        }
    }
}
