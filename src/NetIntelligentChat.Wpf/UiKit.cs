using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace NetIntelligentChat.Wpf
{
    /// <summary>
    /// Шкалы оформления. Размеры шрифта идут ступенями, между которыми видна разница (раньше было шесть почти одинаковых от 11.5 до 14,
    /// и иерархию делал только вес). Скругления тоже три, а не десять. Менять размеры в разметке «на глаз» не нужно: берём ступень отсюда.
    /// </summary>
    internal static class Ui
    {
        /// <summary>Подписи, время, названия групп.</summary>
        public const double Caption = 11;

        /// <summary>Второстепенное: подсказки, значки под полем ввода, статус.</summary>
        public const double Small = 12;

        /// <summary>Элементы интерфейса: кнопки, списки, подписи полей.</summary>
        public const double Body = 13;

        /// <summary>Текст сообщений и поле ввода.</summary>
        public const double Message = 14;

        /// <summary>Моноширинный текст (код, имена инструментов): у Cascadia Mono глифы крупнее, поэтому на полступени ниже текста.</summary>
        public const double Code = 12.5;

        /// <summary>Заголовок раздела.</summary>
        public const double Heading = 16;

        /// <summary>Заголовок первого уровня в ответе.</summary>
        public const double Title = 20;

        /// <summary>Заголовок пустого экрана.</summary>
        public const double Display = 24;

        public const double RadiusControl = 8;
        public const double RadiusPanel = 12;
        public const double RadiusComposer = 14;

        /// <summary>
        /// Движение включено. Берётся из настройки Windows «Анимация в окнах» (в удалённом сеансе она выключена): выключена значит
        /// никаких появлений и мигания, элементы просто стоят. Снимки интерфейса тоже выключают движение, чтобы кадр не пришёлся на середину.
        /// </summary>
        public static bool Animations { get; set; } = SystemParameters.ClientAreaAnimation;

        /// <summary>Новый элемент беседы появляется плавно: за 180 мс проявляется и поднимается на 6 px. Без нужды не мельтешит: только ease-out, без отскоков.</summary>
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

        /// <summary>Контекстное меню в общем оформлении.</summary>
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

        /// <summary>Кнопка со значком и подписью в ряд.</summary>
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
