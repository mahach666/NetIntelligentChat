using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace NetIntelligentChat.Wpf
{
    /// <summary>
    /// Styling scales. Font sizes go in steps with a visible difference between them (there used to be six nearly equal ones from 11.5 to 14,
    /// and the hierarchy was made by weight alone). There are also three corner radii, not ten. Do not change sizes in the markup "by eye": take a step from here.
    /// </summary>
    internal static class Ui
    {
        /// <summary>Captions, time, group names.</summary>
        public const double Caption = 11;

        /// <summary>Secondary: hints, icons under the input box, the status.</summary>
        public const double Small = 12;

        /// <summary>Interface elements: buttons, lists, field captions.</summary>
        public const double Body = 13;

        /// <summary>Message text and the input box.</summary>
        public const double Message = 14;

        /// <summary>Monospaced text (code, tool names): the glyphs of Cascadia Mono are larger, so it is half a step below the text.</summary>
        public const double Code = 12.5;

        /// <summary>A section header.</summary>
        public const double Heading = 16;

        /// <summary>A first-level heading in an answer.</summary>
        public const double Title = 20;

        /// <summary>The heading of the empty screen.</summary>
        public const double Display = 24;

        public const double RadiusControl = 8;
        public const double RadiusPanel = 12;
        public const double RadiusComposer = 14;

        /// <summary>
        /// Motion is on. Taken from the Windows setting "Animation in windows" (it is off in a remote session): off means
        /// no appearing and no blinking, the elements just stand. Interface snapshots also turn motion off so that the frame does not fall in the middle of it.
        /// </summary>
        public static bool Animations { get; set; } = SystemParameters.ClientAreaAnimation;

        /// <summary>A new conversation item appears smoothly: over 180 ms it fades in and rises by 6 px. It does not fuss without need: ease-out only, no bounces.</summary>
        public static void Appear(UIElement element)
        {
            if (!Animations || element == null)
                return;
            var move = new TranslateTransform(0, 6);
            var duration = TimeSpan.FromMilliseconds(180);
            var ease = new QuadraticEase { EasingMode = EasingMode.EaseOut };
            var fade = new DoubleAnimation(0, 1, duration) { EasingFunction = ease };
            fade.Completed += (s, e) =>
            {
                element.BeginAnimation(UIElement.OpacityProperty, null);
                element.ClearValue(UIElement.RenderTransformProperty);
            };
            element.RenderTransform = move;
            element.BeginAnimation(UIElement.OpacityProperty, fade);
            move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(6, 0, duration) { EasingFunction = ease });
        }
    }

    /// <summary>Common styling details: fonts, tooltips, a color by palette key.</summary>
    internal static class UiKit
    {
        /// <summary>The interface font. Segoe UI Variable exists only in Windows 11; Windows 10 uses Segoe UI.</summary>
        public static readonly FontFamily Font = new FontFamily("Segoe UI Variable Text, Segoe UI");

        public static readonly FontFamily Mono = new FontFamily("Cascadia Mono, Consolas");

        /// <summary>Binds a property to a palette brush by key: when the theme changes the color updates itself.</summary>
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

        /// <summary>A tooltip in the common styling. A string set through the ToolTip property would be styled by the host in its own way, so we create it ourselves.</summary>
        public static ToolTip Tip(string text)
        {
            var tip = new ToolTip
            {
                Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 360 },
                FontFamily = Font,
                FontSize = Ui.Small,
            };
            ChatTheme.Attach(tip);
            return tip;
        }

        public static TextBlock Text(string text, double size = Ui.Body, string brush = "Text", FontWeight? weight = null, bool wrap = true)
        {
            var block = new TextBlock { Text = text, FontSize = size, TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap };
            if (weight.HasValue)
                block.FontWeight = weight.Value;
            block.SetResourceReference(TextBlock.ForegroundProperty, brush);
            return block;
        }

        /// <summary>A context menu in the common styling.</summary>
        public static ContextMenu Menu()
        {
            var menu = new ContextMenu { FontFamily = Font, FontSize = Ui.Body };
            ChatTheme.Attach(menu);
            return menu;
        }

        public static MenuItem MenuItem(string header, RoutedEventHandler click)
        {
            var item = new MenuItem { Header = header };
            item.Click += click;
            return item;
        }

        /// <summary>A button with an icon and a caption in a row.</summary>
        public static object IconWithText(string icon, string text, double iconSize = 14, double textSize = Ui.Small, string brush = null)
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
