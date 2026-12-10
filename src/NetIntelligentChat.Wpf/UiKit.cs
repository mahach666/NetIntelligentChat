using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace NetIntelligentChat.Wpf
{
    /// <summary>Общие мелочи оформления: шрифты, подсказки, цвет по ключу палитры.</summary>
    internal static class UiKit
    {
        /// <summary>Шрифт интерфейса. Segoe UI Variable есть только в Windows 11, в Windows 10 берётся Segoe UI.</summary>
        public static readonly FontFamily Font = new FontFamily("Segoe UI Variable Text, Segoe UI");

        public static readonly FontFamily Mono = new FontFamily("Cascadia Mono, Consolas");

        /// <summary>Привязывает свойство к кисти палитры по ключу: при смене темы цвет обновится сам.</summary>
        public static T Themed<T>(this T element, DependencyProperty property, string key) where T : FrameworkElement
        {
            element.SetResourceReference(property, key);
            return element;
        }

        public static T Styled<T>(this T element, string styleKey) where T : FrameworkElement
        {
            element.SetResourceReference(FrameworkElement.StyleProperty, styleKey);
            return element;
        }

        /// <summary>Подсказка в общем оформлении. Строку, заданную свойством ToolTip, клиент оформил бы по-своему, поэтому создаём её сами.</summary>
        public static ToolTip Tip(string text)
        {
            var tip = new ToolTip
            {
                Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 360 },
                FontFamily = Font,
                FontSize = 12,
            };
            ChatTheme.Attach(tip);
            return tip;
        }

        public static TextBlock Text(string text, double size = 13.5, string brush = "Text", FontWeight? weight = null, bool wrap = true)
        {
            var block = new TextBlock { Text = text, FontSize = size, TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap };
            if (weight.HasValue)
                block.FontWeight = weight.Value;
            block.SetResourceReference(TextBlock.ForegroundProperty, brush);
            return block;
        }

        /// <summary>Контекстное меню в общем оформлении.</summary>
        public static ContextMenu Menu()
        {
            var menu = new ContextMenu { FontFamily = Font, FontSize = 13 };
            ChatTheme.Attach(menu);
            return menu;
        }

        public static MenuItem MenuItem(string header, RoutedEventHandler click)
        {
            var item = new MenuItem { Header = header };
            item.Click += click;
            return item;
        }

        /// <summary>Кнопка со значком и подписью в ряд.</summary>
        public static object IconWithText(string icon, string text, double iconSize = 14, double textSize = 12, string brush = null)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var image = Icons.Create(icon, iconSize, brush ?? "Muted");
            image.VerticalAlignment = VerticalAlignment.Center;
            row.Children.Add(image);
            if (!string.IsNullOrEmpty(text))
            {
                var label = new TextBlock { Text = text, FontSize = textSize, Margin = new Thickness(7, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
                if (brush != null)
                    label.SetResourceReference(TextBlock.ForegroundProperty, brush);
                row.Children.Add(label);
            }
            return row;
        }
    }
}
