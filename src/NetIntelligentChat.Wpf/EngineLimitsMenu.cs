using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.Localization;

namespace NetIntelligentChat.Wpf
{
    /// <summary>The usage limits of an external engine's account: a button with the limit that ends first and a panel with all of them.</summary>
    internal sealed class EngineLimitsMenu
    {
        private readonly Popup _popup;
        private readonly Border _panel;
        private readonly StackPanel _rows = new StackPanel { Margin = new Thickness(16, 0, 16, 14) };
        private readonly TextBlock _chipText = new TextBlock { FontSize = Ui.Small, VerticalAlignment = VerticalAlignment.Center };
        private readonly ContentControl _chipIcon = new ContentControl { VerticalAlignment = VerticalAlignment.Center };
        private bool _compact;

        public EngineLimitsMenu(Action opened)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(_chipIcon);
            row.Children.Add(_chipText);
            Chip = new Button { Content = row, Padding = new Thickness(9, 5, 9, 5), Margin = new Thickness(0, 0, 4, 0) }.Styled("ChipButton");
            AutomationProperties.SetAutomationId(Chip, UiIds.EngineLimits);

            var stack = new StackPanel();
            stack.Children.Add(new TextBlock { Text = Loc.T("Usage limits"), FontSize = Ui.Body, FontWeight = FontWeights.SemiBold, Margin = new Thickness(16, 12, 14, 8) }
                .Themed(TextBlock.ForegroundProperty, "Text"));
            stack.Children.Add(_rows);
            _panel = ChoiceMenu.CreatePanel(stack, 340);
            _panel.Focusable = true;
            _panel.FocusVisualStyle = null;
            _panel.PreviewKeyDown += (s, e) =>
            {
                if (e.Key != Key.Escape)
                    return;
                e.Handled = true;
                Close();
                Chip.Focus();
            };
            _popup = ChoiceMenu.CreatePopup(Chip, _panel);
            _popup.Opened += (s, e) =>
            {
                _panel.Focus();
                opened();
            };
            Chip.Click += (s, e) => _popup.IsOpen = !_popup.IsOpen;
        }

        public Button Chip { get; }

        public Popup Popup => _popup;

        public void Close() => _popup.IsOpen = false;

        public void Compact(bool compact)
        {
            _compact = compact;
            _chipText.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            _chipIcon.Margin = new Thickness(0, 0, compact ? 0 : 7, 0);
        }

        /// <param name="note">What the engine is doing or why there is nothing to show; empty: nothing to add.</param>
        public void Show(EngineState state, string note, DateTime now)
        {
            var limits = state.Limits ?? new EngineLimit[0];
            var tightest = EngineLimitTexts.Tightest(limits);
            _chipText.Text = tightest == null ? Loc.T("Limits") : EngineLimitTexts.Short(tightest);
            _chipText.SetResourceReference(TextBlock.ForegroundProperty, tightest == null ? "Muted" : BrushOf(tightest.Level, "Text"));
            _chipIcon.Content = Icons.Create("clock", 14, tightest == null ? "Muted" : BrushOf(tightest.Level, "Muted"));
            Compact(_compact);
            var details = tightest == null
                ? Loc.T("How much of the engine's account limits is used. Click to read them.")
                : string.Join("\n", limits.Select(l => (EngineLimitTexts.Short(l) + ". " + EngineLimitTexts.Reset(l, now)).Trim()));
            AutomationProperties.SetName(Chip, Loc.T("Usage limits") + ": " + details);
            Chip.ToolTip = UiKit.Tip(details);

            _rows.Children.Clear();
            foreach (var limit in limits)
                _rows.Children.Add(Row(limit, now));
            if (!string.IsNullOrEmpty(note))
                _rows.Children.Add(Caption(note));
            else if (limits.Count == 0 && (state.Limits != null || !state.HasLimits))
                _rows.Children.Add(Caption(Loc.T("The engine reported no limits.")));
            else if (state.LimitsAt != null)
                _rows.Children.Add(Caption(Loc.F("Updated at {0}", state.LimitsAt.Value.ToLocalTime().ToString("t", CultureInfo.CurrentCulture))));
        }

        /// <summary>The content of the panel for interface snapshots.</summary>
        public FrameworkElement TakePanelForPreview()
        {
            _popup.Child = null;
            return _panel;
        }

        private static string BrushOf(EngineLimitLevel level, string normal) =>
            level == EngineLimitLevel.Critical ? "Danger" : level == EngineLimitLevel.Warning ? "Warn" : normal;

        private static TextBlock Caption(string text) =>
            new TextBlock { Text = text, FontSize = Ui.Caption, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) }.Themed(TextBlock.ForegroundProperty, "Faint");

        private static UIElement Row(EngineLimit limit, DateTime now)
        {
            var row = new StackPanel { Margin = new Thickness(0, 4, 0, 10) };
            var top = new DockPanel();
            var percent = new TextBlock { Text = EngineLimitTexts.Percent(limit), FontSize = Ui.Body, FontWeight = FontWeights.Medium }.Themed(TextBlock.ForegroundProperty, BrushOf(limit.Level, "Text"));
            DockPanel.SetDock(percent, Dock.Right);
            top.Children.Add(percent);
            top.Children.Add(new TextBlock { Text = limit.Name, FontSize = Ui.Body, TextTrimming = TextTrimming.CharacterEllipsis }.Themed(TextBlock.ForegroundProperty, "Text"));
            row.Children.Add(top);

            var bar = new Grid { Height = 6, Margin = new Thickness(0, 5, 0, 0) };
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(limit.UsedPercent, GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100 - limit.UsedPercent, GridUnitType.Star) });
            var track = new Border { CornerRadius = new CornerRadius(3) }.Themed(Border.BackgroundProperty, "Border");
            Grid.SetColumnSpan(track, 2);
            bar.Children.Add(track);
            bar.Children.Add(new Border { CornerRadius = new CornerRadius(3) }.Themed(Border.BackgroundProperty, BrushOf(limit.Level, "Accent")));
            row.Children.Add(bar);

            var reset = EngineLimitTexts.Reset(limit, now);
            if (reset.Length > 0)
                row.Children.Add(Caption(reset));
            return row;
        }
    }
}
