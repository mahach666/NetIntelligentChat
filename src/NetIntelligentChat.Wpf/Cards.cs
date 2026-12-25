using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Localization;

namespace NetIntelligentChat.Wpf
{
    internal sealed class CardButton
    {
        public CardButton(string text, string automationId)
        {
            Text = text;
            AutomationId = automationId;
        }

        public string Text { get; }
        public string AutomationId { get; }
    }

    /// <summary>
    /// A card with a question to the user inside the chat window: a title, lines and buttons. After the choice it collapses into one line.
    /// Used for confirming writes in the host and for questions from external engines.
    /// </summary>
    internal sealed class DecisionCard : Border
    {
        private readonly TaskCompletionSource<int> _result = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly string _title;
        private readonly int _approveIndex;
        private readonly int _approveAlwaysIndex;
        private readonly string _subject;

        /// <param name="accentKey">The palette color key for the icon and the title background (Warn for writes, Accent for engine questions).</param>
        /// <param name="approveIndex">The button that means "yes": after the choice a check mark is shown next to it in the collapsed line. -1: no judgement.</param>
        /// <param name="subject">What was decided, briefly ("add a note"): after the answer the collapsed line reads like "Confirmed · add a note". Without it the line has the card title and the name of the pressed button.</param>
        /// <param name="approveAlwaysIndex">A second "yes" button (“Always allow”) that counts as a confirmation too; -1: there is none.</param>
        /// <param name="numbersAreIds"><see cref="ChatProfile.HashNumbersAreIds"/> of the host: <c>#392205</c> in a line gets no colour swatch.</param>
        public DecisionCard(string title, IEnumerable<string> lines, IReadOnlyList<CardButton> buttons, string accentKey, int approveIndex = -1, string subject = null, int approveAlwaysIndex = -1, bool numbersAreIds = false)
        {
            _title = title;
            _subject = subject;
            _approveIndex = approveIndex;
            _approveAlwaysIndex = approveAlwaysIndex;
            CornerRadius = new CornerRadius(Ui.RadiusPanel);
            BorderThickness = new Thickness(1);
            Padding = new Thickness(0);
            Margin = new Thickness(0, 10, 0, 10);
            this.Themed(BackgroundProperty, "Raised").Themed(BorderBrushProperty, "BorderStrong");
            AccentKey = accentKey;

            // The title is on a background of the question's color: a write (Warn) and an engine question (Accent) differ at once. There is no colored stripe on the left.
            var header = new StackPanel { Orientation = Orientation.Horizontal };
            var icon = Icons.Create("lock", 15, accentKey);
            icon.Margin = new Thickness(0, 1, 9, 0);
            icon.VerticalAlignment = VerticalAlignment.Top;
            header.Children.Add(icon);
            header.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = Ui.Message, TextWrapping = TextWrapping.Wrap, MaxWidth = 620 }.Themed(TextBlock.ForegroundProperty, "Text"));
            var headerBand = new Border { Padding = new Thickness(14, 11, 14, 11), CornerRadius = new CornerRadius(Ui.RadiusPanel - 1, Ui.RadiusPanel - 1, 0, 0), Child = header }
                .Themed(BackgroundProperty, accentKey + "Soft");

            var details = new Grid { Margin = new Thickness(14, 10, 14, 0) };
            details.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            details.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            foreach (var line in lines ?? new string[0])
                AddDetail(details, line, numbersAreIds);

            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(14, 12, 14, 14) };
            for (var i = 0; i < buttons.Count; i++)
            {
                var index = i;
                var primary = i == 0;
                var button = new Button { Content = buttons[i].Text, Padding = new Thickness(16, 6, 16, 6), Margin = new Thickness(0, 0, 8, 0) };
                if (primary)
                    button.Styled("PrimaryButton");
                AutomationProperties.SetAutomationId(button, buttons[i].AutomationId);
                button.Click += (s, e) => Resolve(index, buttons[index].Text);
                row.Children.Add(button);
            }

            var body = new StackPanel();
            body.Children.Add(headerBand);
            body.Children.Add(details);
            body.Children.Add(row);
            Child = body;
        }

        /// <summary>
        /// A line like "Type: Projects folder" is split into a label and a value in two columns (so checking a write against the intent is faster),
        /// the other lines go as plain text. The label is recognized by a short beginning before ": "; JSON and long phrases are left alone.
        /// </summary>
        private static void AddDetail(Grid grid, string line, bool numbersAreIds)
        {
            if (string.IsNullOrWhiteSpace(line))
                return;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var row = grid.RowDefinitions.Count - 1;
            var split = line.IndexOf(": ", StringComparison.Ordinal);
            var key = split > 0 && split <= 28 ? line.Substring(0, split) : null;
            if (key != null && key.IndexOfAny(new[] { '{', '}', '[', ']', '"', '\n' }) < 0)
            {
                var label = new TextBlock { Text = key, FontSize = Ui.Small, Margin = new Thickness(0, 3, 16, 3), VerticalAlignment = VerticalAlignment.Top }.Themed(TextBlock.ForegroundProperty, "Muted");
                var value = new TextBlock { FontSize = Ui.Body, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2) }.Themed(TextBlock.ForegroundProperty, "Text");
                Fill(value, line.Substring(split + 2), numbersAreIds);
                Grid.SetRow(label, row);
                Grid.SetRow(value, row);
                Grid.SetColumn(value, 1);
                grid.Children.Add(label);
                grid.Children.Add(value);
                return;
            }
            var plain = new TextBlock { FontSize = Ui.Small, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 3) }.Themed(TextBlock.ForegroundProperty, "Muted");
            Fill(plain, line, numbersAreIds);
            Grid.SetRow(plain, row);
            Grid.SetColumnSpan(plain, 2);
            grid.Children.Add(plain);
        }

        /// <summary>
        /// The text of a line. A colour written in it as <c>#RRGGBB</c> or <c>#AARRGGBB</c> gets a small swatch in front of it, so the user sees the colour
        /// a tool is about to use (the remark, the highlight) and does not have to read the code. The text of the colour stays next to the swatch.
        /// </summary>
        private static void Fill(TextBlock block, string text, bool numbersAreIds)
        {
            if (!ColorTokens.HasColor(text, numbersAreIds))
            {
                block.Text = text;
                return;
            }
            foreach (var part in ColorTokens.Split(text, numbersAreIds))
            {
                if (part.IsColor)
                    block.Inlines.Add(new InlineUIContainer(Swatch(part)) { BaselineAlignment = BaselineAlignment.Center });
                block.Inlines.Add(new Run(part.Text));
            }
        }

        /// <summary>A rounded square in the given colour. The thin frame keeps a white or a very dark colour visible on the card; a transparent colour shows the card through.</summary>
        private static Border Swatch(ColorPart part)
        {
            var brush = new SolidColorBrush(Color.FromArgb((byte)(part.Argb >> 24), (byte)(part.Argb >> 16), (byte)(part.Argb >> 8), (byte)part.Argb));
            brush.Freeze();
            var swatch = new Border
            {
                Width = 14,
                Height = 14,
                CornerRadius = new CornerRadius(3),
                BorderThickness = new Thickness(1),
                Background = brush,
                Margin = new Thickness(0, 0, 5, 0),
            }.Themed(Border.BorderBrushProperty, "BorderStrong");
            AutomationProperties.SetAutomationId(swatch, UiIds.ColorSwatch);
            AutomationProperties.SetName(swatch, part.Text);
            return swatch;
        }

        public string AccentKey { get; }

        /// <summary>The index of the pressed button, or -1 if the question was closed without an answer (the time ran out, the chat was closed).</summary>
        public Task<int> Result => _result.Task;

        public void Resolve(int index, string summary)
        {
            if (!_result.TrySetResult(index))
                return;
            var verdict = index < 0 ? "faint" : index == _approveIndex || (_approveAlwaysIndex >= 0 && index == _approveAlwaysIndex) ? "ok" : "no";
            if (_subject != null)
                Collapse(verdict == "ok" ? Loc.T("Confirmed") : verdict == "no" ? Loc.T("Declined") : Loc.F("No answer ({0})", summary), _subject, verdict);
            else
                Collapse(index < 0 ? summary : _title + ": " + summary, null, verdict);
        }

        private void Collapse(string text, string rest, string verdict)
        {
            BorderThickness = new Thickness(0);
            Padding = new Thickness(0);
            Margin = new Thickness(0, 4, 0, 4);
            this.Themed(BackgroundProperty, "Bg");
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var icon = verdict == "ok" ? Icons.Create("check", 14, "Success", 1.8)
                : verdict == "no" ? Icons.Create("close", 14, "Danger", 1.8)
                : Icons.Create("close", 14, "Faint", 1.8);
            icon.VerticalAlignment = VerticalAlignment.Center;
            icon.Margin = new Thickness(0, 0, 8, 0);
            row.Children.Add(icon);
            var line = new TextBlock { FontSize = Ui.Small, TextWrapping = TextWrapping.Wrap, MaxWidth = 680 }.Themed(TextBlock.ForegroundProperty, "Muted");
            if (rest == null)
            {
                line.Text = text;
            }
            else
            {
                // The decision is more prominent than its subject: "Confirmed" gets the weight and the color of the text, the following "· add a note" is quieter.
                var verdictRun = new System.Windows.Documents.Run(text) { FontWeight = FontWeights.SemiBold };
                verdictRun.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "Text");
                line.Inlines.Add(verdictRun);
                line.Inlines.Add(new System.Windows.Documents.Run("  ·  " + rest));
            }
            row.Children.Add(line);
            Child = row;
        }
    }
}
