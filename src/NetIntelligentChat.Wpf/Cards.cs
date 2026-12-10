using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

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
    /// Карточка с вопросом пользователю внутри окна чата: заголовок, строки и кнопки. После выбора сворачивается в одну строку.
    /// Используется для подтверждения записи в Pilot и для вопросов внешних движков.
    /// </summary>
    internal sealed class DecisionCard : Border
    {
        private readonly TaskCompletionSource<int> _result = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly string _title;
        private readonly int _approveIndex;

        /// <param name="accentKey">Ключ цвета палитры для полоски слева (Warn для записи, Accent для вопросов движка).</param>
        /// <param name="approveIndex">Кнопка, которая означает «да»: после выбора в свёрнутой строке рядом с ней галочка. -1: без оценки.</param>
        public DecisionCard(string title, IEnumerable<string> lines, IReadOnlyList<CardButton> buttons, string accentKey, int approveIndex = -1)
        {
            _title = title;
            _approveIndex = approveIndex;
            CornerRadius = new CornerRadius(12);
            BorderThickness = new Thickness(1);
            Padding = new Thickness(0);
            Margin = new Thickness(0, 8, 0, 8);
            this.Themed(BackgroundProperty, "Raised").Themed(BorderBrushProperty, accentKey);
            AccentKey = accentKey;

            var stripe = new Border { Width = 4, CornerRadius = new CornerRadius(11, 0, 0, 11) }.Themed(BackgroundProperty, accentKey);
            var body = new StackPanel { Margin = new Thickness(14, 12, 14, 12) };

            var header = new StackPanel { Orientation = Orientation.Horizontal };
            var icon = Icons.Create("lock", 15, accentKey);
            icon.Margin = new Thickness(0, 1, 8, 0);
            header.Children.Add(icon);
            header.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 14, TextWrapping = TextWrapping.Wrap, MaxWidth = 640 }.Themed(TextBlock.ForegroundProperty, "Text"));
            body.Children.Add(header);

            foreach (var line in lines ?? new string[0])
                body.Children.Add(new TextBlock { Text = line, TextWrapping = TextWrapping.Wrap, FontSize = 12.5, Margin = new Thickness(23, 5, 0, 0) }.Themed(TextBlock.ForegroundProperty, "Muted"));

            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(23, 12, 0, 0) };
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
            body.Children.Add(row);

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(body, 1);
            grid.Children.Add(stripe);
            grid.Children.Add(body);
            Child = grid;
        }

        public string AccentKey { get; }

        /// <summary>Индекс нажатой кнопки или -1, если вопрос закрыт без ответа (время вышло, чат закрыт).</summary>
        public Task<int> Result => _result.Task;

        public void Resolve(int index, string summary)
        {
            if (!_result.TrySetResult(index))
                return;
            Collapse(index < 0 ? summary : _title + ": " + summary, index < 0 ? "faint" : index == _approveIndex ? "ok" : "no");
        }

        private void Collapse(string text, string verdict)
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
            row.Children.Add(new TextBlock { Text = text, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, MaxWidth = 700 }.Themed(TextBlock.ForegroundProperty, "Muted"));
            Child = row;
        }
    }
}
