using System;
using System.Collections.Generic;
using System.Linq;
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
    /// <summary>An item of the choice list: an icon, a name, an explanation in one or two lines.</summary>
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

        /// <summary>The palette brush key for the icon (Muted, Warn, Danger…).</summary>
        public string IconBrush { get; }

        public string Title { get; }
        public string Description { get; }
        public string AutomationId { get; }

        public bool SameAs(ChoiceOption other) =>
            Id == other.Id && Icon == other.Icon && IconBrush == other.IconBrush && Title == other.Title && Description == other.Description && AutomationId == other.AutomationId;
    }

    /// <summary>
    /// A button under the input box that opens a list of options with explanations: an icon, a name, a description, a check mark at the selected one.
    /// The access mode and the reasoning effort pickers are built with it. The list closes on Esc and on a click outside, and is navigated with the arrow keys.
    /// </summary>
    internal sealed class ChoiceMenu
    {
        private readonly Popup _popup;
        private readonly Border _panel;
        private readonly StackPanel _rows = new StackPanel { Margin = new Thickness(4, 0, 4, 4) };
        private readonly TextBlock _note = new TextBlock { FontSize = Ui.Small, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(16, 0, 16, 10), Visibility = Visibility.Collapsed };
        private readonly TextBlock _chipText = new TextBlock { FontSize = Ui.Small, VerticalAlignment = VerticalAlignment.Center };
        private readonly FrameworkElement _chipIconHost;
        private readonly ContentControl _chipIcon = new ContentControl { VerticalAlignment = VerticalAlignment.Center };
        private readonly Action<string> _pick;
        private IReadOnlyList<ChoiceOption> _options = new ChoiceOption[0];
        private string _selected;
        private bool _compact;
        private string _chipLabel = "";

        /// <param name="header">The header of the list ("Mode").</param>
        /// <param name="keys">The keys of the hint to the right of the header (optional), for example "Shift" and "Tab".</param>
        /// <param name="keysCaption">The words after the keys, for example "switch".</param>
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
            stack.Children.Add(_note.Themed(TextBlock.ForegroundProperty, "Muted"));
            stack.Children.Add(new ScrollViewer { Content = _rows, MaxHeight = 400, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false });
            stack.Children.Add(Footer);

            _panel = CreatePanel(stack, width);
            KeyboardNavigation.SetDirectionalNavigation(_rows, KeyboardNavigationMode.Cycle);
            KeyboardNavigation.SetTabNavigation(_rows, KeyboardNavigationMode.Continue);
            KeyboardNavigation.SetTabNavigation(stack, KeyboardNavigationMode.Cycle);
            _panel.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    e.Handled = true;
                    Close();
                    Chip.Focus();
                }
            };

            _popup = CreatePopup(Chip, _panel);
            _popup.Opened += (s, e) =>
            {
                FocusSelected();
                Opened?.Invoke();
            };
        }

        /// <summary>The frame of a list window with its shadow, shared by the windows that open from the buttons under the input box.</summary>
        internal static Border CreatePanel(UIElement content, double width)
        {
            var panel = new Border
            {
                Width = width,
                CornerRadius = new CornerRadius(Ui.RadiusComposer),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(14, 14, 14, 10), // margins are needed for the shadow: the list window is transparent, and without margins it would be clipped
                Child = content,
                Effect = new DropShadowEffect { BlurRadius = 20, ShadowDepth = 4, Direction = 270, Opacity = 0.3, Color = Colors.Black },
            }.Themed(Border.BackgroundProperty, "Raised").Themed(Border.BorderBrushProperty, "BorderStrong");
            TextElement.SetFontFamily(panel, UiKit.Font);
            TextElement.SetFontSize(panel, 13);
            panel.SetResourceReference(TextElement.ForegroundProperty, "Text");
            ChatTheme.Attach(panel);
            return panel;
        }

        internal static Popup CreatePopup(Button chip, UIElement panel) => new Popup
        {
            PlacementTarget = chip,
            Placement = PlacementMode.Top,
            StaysOpen = false,
            AllowsTransparency = true,
            PopupAnimation = PopupAnimation.Fade,
            VerticalOffset = 6,
            Child = panel,
        };

        /// <summary>The list was opened.</summary>
        public event Action Opened;

        /// <summary>Buttons under the list; empty by default.</summary>
        public WrapPanel Footer { get; } = new WrapPanel { Margin = new Thickness(8, 0, 8, 6) };

        /// <summary>A line above the options: what the list is waiting for or what went wrong. Empty: no line.</summary>
        public void SetNote(string text)
        {
            _note.Text = text ?? "";
            _note.Visibility = _note.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        /// <summary>A button in the panel under the input box.</summary>
        public Button Chip { get; }

        /// <summary>The list window. It has to be put into the same tree as the button so that it gets the styling.</summary>
        public Popup Popup => _popup;

        public bool IsOpen => _popup.IsOpen;

        public string Selected => _selected;

        public IReadOnlyList<ChoiceOption> Options => _options;

        /// <summary>Sets the options and the selected one. The button caption is taken from the selected one.</summary>
        public void SetOptions(IReadOnlyList<ChoiceOption> options, string selectedId)
        {
            options = options ?? new ChoiceOption[0];
            if (_rows.Children.Count > 0 && selectedId == _selected && options.Count == _options.Count && options.Zip(_options, (a, b) => a.SameAs(b)).All(same => same))
                return; // new buttons would lose a click that has just begun and the place of the keyboard focus

            _options = options;
            _selected = selectedId;
            var focused = _rows.IsKeyboardFocusWithin;
            var place = (Keyboard.FocusedElement as Button)?.Tag;
            Rebuild();
            UpdateChip();
            if (focused)
                FocusRow(place); // an open list was filled anew
        }

        /// <summary>The button caption: the name of the selected option, and in a narrow window only the icon.</summary>
        public void Compact(bool compact)
        {
            _compact = compact;
            UpdateChip();
        }

        /// <summary>The caption for screen readers and the button's tooltip.</summary>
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

        /// <summary>The next option in a cycle (for the hotkey).</summary>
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

        /// <summary>The content of the list for interface snapshots: a window without a nested tree is not drawn.</summary>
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

            var button = new Button { Content = grid, HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(10, 9, 8, 9), Margin = new Thickness(0, 1, 0, 1), Tag = option.Id }.Styled("RowButton");
            if (selected)
                button.SetResourceReference(Control.BackgroundProperty, "Hover");
            if (!string.IsNullOrEmpty(option.AutomationId))
                AutomationProperties.SetAutomationId(button, option.AutomationId);
            AutomationProperties.SetName(button, option.Title + (selected ? " (" + Loc.T("selected") + ")" : "") + ". " + option.Description);
            button.Click += (s, e) =>
            {
                Close();
                // The focus was inside the window that closed and would be lost: the next Tab would start "nowhere". Return it to the button.
                Chip.Focus();
                _pick(option.Id);
            };
            return button;
        }

        private void FocusSelected() => FocusRow(_selected);

        /// <summary>Moves the focus to the row of this option; if there is none, to the selected one, else to the first.</summary>
        private void FocusRow(object id)
        {
            var rows = _rows.Children.OfType<Button>().ToArray();
            (rows.FirstOrDefault(r => Equals(r.Tag, id)) ?? rows.FirstOrDefault(r => Equals(r.Tag, _selected)) ?? rows.FirstOrDefault())?.Focus();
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
