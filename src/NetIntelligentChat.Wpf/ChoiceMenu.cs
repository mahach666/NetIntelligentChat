using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using NetIntelligentChat.Core.Localization;

namespace NetIntelligentChat.Wpf
{
    /// <summary>Пункт списка выбора: значок, название, пояснение в одну-две строки.</summary>
    internal sealed class ChoiceOption
    {
        public ChoiceOption(string id, string icon, string iconBrush, string title, string description, string automationId = null)
        {
            Id = id;
            Icon = icon;
            IconBrush = iconBrush;
            Title = title;
            Description = description;
            AutomationId = automationId;
        }

        public string Id { get; }
        public string Icon { get; }

        /// <summary>Ключ кисти палитры для значка (Muted, Warn, Danger…).</summary>
        public string IconBrush { get; }

        public string Title { get; }
        public string Description { get; }
        public string AutomationId { get; }
    }

    /// <summary>
    /// Кнопка под полем ввода, которая открывает список вариантов с пояснениями: значок, название, описание, галочка у выбранного.
    /// Так сделаны выбор режима доступа и усилия рассуждения. Список закрывается по Esc и щелчку снаружи, листается стрелками.
    /// </summary>
    internal sealed class ChoiceMenu
    {
        private readonly Popup _popup;
        private readonly Border _panel;
        private readonly StackPanel _rows = new StackPanel { Margin = new Thickness(4, 0, 4, 4) };
        private readonly TextBlock _chipText = new TextBlock { FontSize = Ui.Small, VerticalAlignment = VerticalAlignment.Center };
        private readonly FrameworkElement _chipIconHost;
        private readonly ContentControl _chipIcon = new ContentControl { VerticalAlignment = VerticalAlignment.Center };
        private readonly Action<string> _pick;
        private IReadOnlyList<ChoiceOption> _options = new ChoiceOption[0];
        private string _selected;
        private bool _compact;
        private string _chipLabel = "";

        /// <param name="header">Заголовок списка («Режим»).</param>
        /// <param name="keysHint">Подсказка клавиш справа от заголовка (необязательно): клавиши через «+», затем слова, например «Shift|Tab» и «переключить».</param>
        public ChoiceMenu(string header, string[] keys, string keysCaption, Action<string> pick, double width = 380)
        {
            _pick = pick;

            Chip = new Button { Padding = new Thickness(9, 5, 8, 5), Margin = new Thickness(0, 0, 4, 0) }.Styled("ChipButton");
            var chipRow = new StackPanel { Orientation = Orientation.Horizontal };
            _chipIcon.Margin = new Thickness(0, 0, 7, 0);
            _chipIconHost = _chipIcon;
            var chevron = Icons.Create("chevronDown", 12, "Faint");
            chevron.VerticalAlignment = VerticalAlignment.Center;
            chevron.Margin = new Thickness(6, 1, 0, 0);
            chipRow.Children.Add(_chipIcon);
            chipRow.Children.Add(_chipText);
            chipRow.Children.Add(chevron);
            Chip.Content = chipRow;
            Chip.Click += (s, e) => Toggle();

            var title = new TextBlock { Text = header, FontSize = Ui.Body, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center }
                .Themed(TextBlock.ForegroundProperty, "Text");
            var top = new DockPanel { Margin = new Thickness(16, 12, 14, 8) };
            if (keys != null && keys.Length > 0)
            {
                var hint = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                for (var i = 0; i < keys.Length; i++)
                {
                    if (i > 0)
                        hint.Children.Add(new TextBlock { Text = "+", FontSize = Ui.Caption, Margin = new Thickness(4, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center }.Themed(TextBlock.ForegroundProperty, "Faint"));
                    hint.Children.Add(KeyCap(keys[i]));
                }
                hint.Children.Add(new TextBlock { Text = keysCaption, FontSize = Ui.Caption, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center }.Themed(TextBlock.ForegroundProperty, "Faint"));
                DockPanel.SetDock(hint, Dock.Right);
                top.Children.Add(hint);
            }
            top.Children.Add(title);

            var stack = new StackPanel();
            stack.Children.Add(top);
            stack.Children.Add(_rows);

            _panel = new Border
            {
                Width = width,
                CornerRadius = new CornerRadius(Ui.RadiusComposer),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(14, 14, 14, 10), // поля нужны для тени: окно списка прозрачное и без полей её обрежет
                Child = stack,
                Effect = new DropShadowEffect { BlurRadius = 20, ShadowDepth = 4, Direction = 270, Opacity = 0.3, Color = Colors.Black },
            }.Themed(Border.BackgroundProperty, "Raised").Themed(Border.BorderBrushProperty, "BorderStrong");
            TextElement.SetFontFamily(_panel, UiKit.Font);
            TextElement.SetFontSize(_panel, 13);
            _panel.SetResourceReference(TextElement.ForegroundProperty, "Text");
            KeyboardNavigation.SetDirectionalNavigation(_rows, KeyboardNavigationMode.Cycle);
            KeyboardNavigation.SetTabNavigation(_rows, KeyboardNavigationMode.Cycle);
            ChatTheme.Attach(_panel);
            _panel.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    Close();
                    Chip.Focus();
                }
            };

            _popup = new Popup
            {
                PlacementTarget = Chip,
                Placement = PlacementMode.Top,
                StaysOpen = false,
                AllowsTransparency = true,
                PopupAnimation = PopupAnimation.Fade,
                VerticalOffset = 6,
                Child = _panel,
            };
            _popup.Opened += (s, e) => FocusSelected();
        }

        /// <summary>Кнопка в панели под полем ввода.</summary>
        public Button Chip { get; }

        /// <summary>Окно списка. Его нужно положить в то же дерево, что и кнопка, чтобы оно получило оформление.</summary>
        public Popup Popup => _popup;

        public bool IsOpen => _popup.IsOpen;

        public string Selected => _selected;

        public IReadOnlyList<ChoiceOption> Options => _options;

        /// <summary>Задаёт варианты и выбранный. Подпись кнопки берётся у выбранного.</summary>
        public void SetOptions(IReadOnlyList<ChoiceOption> options, string selectedId)
        {
            _options = options ?? new ChoiceOption[0];
            _selected = selectedId;
            Rebuild();
            UpdateChip();
        }

        /// <summary>Подпись кнопки: название выбранного варианта, а в узком окне только значок.</summary>
        public void Compact(bool compact)
        {
            _compact = compact;
            UpdateChip();
        }

        /// <summary>Подпись для чтения с экрана и подсказка кнопки.</summary>
        public void Describe(string automationName, string tooltip, string chipLabel = null)
        {
            AutomationProperties.SetName(Chip, automationName);
            Chip.ToolTip = UiKit.Tip(tooltip);
            if (chipLabel != null)
            {
                _chipLabel = chipLabel;
                UpdateChip();
            }
        }

        public void Toggle() => _popup.IsOpen = !_popup.IsOpen;

        public void Close() => _popup.IsOpen = false;

        /// <summary>Следующий вариант по кругу (для горячей клавиши).</summary>
        public string Next()
        {
            if (_options.Count == 0)
                return _selected;
            var index = 0;
            for (var i = 0; i < _options.Count; i++)
            {
                if (_options[i].Id == _selected)
                {
                    index = (i + 1) % _options.Count;
                    break;
                }
            }
            return _options[index].Id;
        }

        /// <summary>Содержимое списка для снимков интерфейса: окно без вложенного дерева не рисуется.</summary>
        public FrameworkElement TakePanelForPreview()
        {
            _popup.Child = null;
            return _panel;
        }

        private void UpdateChip()
        {
            ChoiceOption current = null;
            foreach (var option in _options)
            {
                if (option.Id == _selected)
                    current = option;
            }
            if (current == null)
                return;
            _chipIcon.Content = Icons.Create(current.Icon, 14, current.IconBrush);
            _chipText.Text = _chipLabel.Length > 0 ? _chipLabel : current.Title;
            _chipText.SetResourceReference(TextBlock.ForegroundProperty, "Text");
            _chipText.Visibility = _compact ? Visibility.Collapsed : Visibility.Visible;
            _chipIcon.Margin = new Thickness(0, 0, _compact ? 0 : 7, 0);
        }

        private void Rebuild()
        {
            _rows.Children.Clear();
            foreach (var option in _options)
                _rows.Children.Add(Row(option));
        }

        private UIElement Row(ChoiceOption option)
        {
            var selected = option.Id == _selected;
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });

            var icon = Icons.Create(option.Icon, 18, option.IconBrush);
            icon.HorizontalAlignment = HorizontalAlignment.Left;
            icon.VerticalAlignment = VerticalAlignment.Top;
            icon.Margin = new Thickness(2, 2, 0, 0);
            grid.Children.Add(icon);

            var texts = new StackPanel();
            texts.Children.Add(new TextBlock { Text = option.Title, FontSize = Ui.Body, FontWeight = FontWeights.Medium }.Themed(TextBlock.ForegroundProperty, "Text"));
            if (!string.IsNullOrEmpty(option.Description))
                texts.Children.Add(new TextBlock { Text = option.Description, FontSize = Ui.Small, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0), LineHeight = 17 }.Themed(TextBlock.ForegroundProperty, "Muted"));
            Grid.SetColumn(texts, 1);
            grid.Children.Add(texts);

            if (selected)
            {
                var check = Icons.Create("check", 15, "Text", 1.9);
                check.HorizontalAlignment = HorizontalAlignment.Right;
                check.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(check, 2);
                grid.Children.Add(check);
            }

            var button = new Button { Content = grid, Padding = new Thickness(10, 9, 8, 9), Margin = new Thickness(0, 1, 0, 1), Tag = option.Id }.Styled("RowButton");
            if (selected)
                button.SetResourceReference(Control.BackgroundProperty, "Hover");
            if (!string.IsNullOrEmpty(option.AutomationId))
                AutomationProperties.SetAutomationId(button, option.AutomationId);
            AutomationProperties.SetName(button, option.Title + (selected ? " (" + Loc.T("selected") + ")" : "") + ". " + option.Description);
            button.Click += (s, e) =>
            {
                Close();
                // Фокус был внутри закрывшегося окна и пропал бы: следующий Tab начинался бы «в никуда». Возвращаем его на кнопку.
                Chip.Focus();
                _pick(option.Id);
            };
            return button;
        }

        private void FocusSelected()
        {
            foreach (var child in _rows.Children)
            {
                if (child is Button button && Equals(button.Tag, _selected))
                {
                    button.Focus();
                    return;
                }
            }
            if (_rows.Children.Count > 0 && _rows.Children[0] is Button first)
                first.Focus();
        }

        private static Border KeyCap(string text) =>
            new Border
            {
                CornerRadius = new CornerRadius(5),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(5, 1, 5, 1),
                MinWidth = 20,
                Child = new TextBlock { Text = text, FontSize = Ui.Caption, TextAlignment = TextAlignment.Center }.Themed(TextBlock.ForegroundProperty, "Muted"),
            }.Themed(Border.BackgroundProperty, "Surface").Themed(Border.BorderBrushProperty, "Border");
    }
}
