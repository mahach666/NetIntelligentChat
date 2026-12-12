using System;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.Localization;

namespace NetIntelligentChat.Wpf
{
    /// <summary>Ответ ассистента: текст с разметкой (выделяется и копируется) и сворачиваемые рассуждения модели.</summary>
    internal sealed class AssistantMessage : StackPanel
    {
        private readonly RichTextBox _body;
        private readonly StringBuilder _text = new StringBuilder();
        private readonly StringBuilder _thoughts = new StringBuilder();
        private readonly Expander _thoughtsExpander;
        private readonly TextBlock _thoughtsText;
        private readonly Button _copy;
        private bool _renderScheduled;

        public AssistantMessage()
        {
            Margin = new Thickness(0, 8, 0, 10);
            Background = Brushes.Transparent; // вся площадь сообщения ловит мышь: по наведению появляется «Копировать»
            _body = new RichTextBox
            {
                IsReadOnly = true,
                FontSize = Ui.Message,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Visibility = Visibility.Collapsed, // пока текста нет (идут только рассуждения или инструменты), пустое поле не занимает места
                IsDocumentEnabled = true,          // нужно, чтобы работали кнопки «Копировать» в блоках кода
            };
            AutomationProperties.SetAutomationId(_body, UiIds.AssistantMessage);

            _thoughtsText = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = Ui.Small, LineHeight = 18, Margin = new Thickness(19, 2, 0, 8) }
                .Themed(TextBlock.ForegroundProperty, "Muted");
            _thoughtsExpander = new Expander
            {
                Header = Loc.T("Ход рассуждений"),
                IsExpanded = false,
                Visibility = Visibility.Collapsed,
                Content = _thoughtsText,
                FontSize = Ui.Small,
                Margin = new Thickness(0, 0, 0, 4),
            };

            _copy = new Button
            {
                Content = UiKit.IconWithText("copy", Loc.T("Копировать")),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(-6, 4, 0, 0),
                Padding = new Thickness(7, 3, 9, 3),
                Visibility = Visibility.Collapsed,
                Opacity = 0,
            }.Styled("GhostButton");
            AutomationProperties.SetAutomationId(_copy, UiIds.CopyAnswer);
            AutomationProperties.SetName(_copy, Loc.T("Копировать ответ"));
            _copy.Click += (s, e) =>
            {
                if (Clipboard2.TrySetText(_text.ToString()))
                    _copy.Content = UiKit.IconWithText("check", Loc.T("Скопировано"), 14, Ui.Small, "Success");
            };

            Children.Add(_thoughtsExpander);
            Children.Add(_body);
            Children.Add(_copy);

            // Действие над ответом нужно не всегда: показываем его при наведении мыши и при работе с клавиатуры, в покое оно не отвлекает.
            MouseEnter += (s, e) => ShowActions(true);
            MouseLeave += (s, e) => ShowActions(IsKeyboardFocusWithin);
            IsKeyboardFocusWithinChanged += (s, e) => ShowActions(IsMouseOver || IsKeyboardFocusWithin);
        }

        private void ShowActions(bool visible) => _copy.Opacity = visible ? 1 : 0;

        /// <summary>Ответ закончен: появляется кнопка копирования всего ответа.</summary>
        public void Complete()
        {
            if (_text.Length > 0)
                _copy.Visibility = Visibility.Visible;
        }

        public string Text => _text.ToString();

        public void AppendText(string chunk)
        {
            _text.Append(chunk);
            ScheduleRender();
        }

        public void AppendThought(string chunk)
        {
            _thoughts.Append(chunk);
            _thoughtsText.Text = _thoughts.ToString();
            _thoughtsExpander.Visibility = Visibility.Visible;
        }

        private void ScheduleRender()
        {
            if (_renderScheduled)
                return;
            _renderScheduled = true;
            // Фоновый приоритет склеивает поток мелких фрагментов в одну перерисовку.
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _renderScheduled = false;
                if (_text.Length > 0)
                    _body.Visibility = Visibility.Visible;
                _body.Document = FlowRenderer.Render(_text.ToString());
            }), DispatcherPriority.Background);
        }
    }

    /// <summary>
    /// Строка вызова инструмента: значок состояния, имя и, пока не готово, статус. Без рамки и подложки: вызовы идут тихой строкой между
    /// репликами и не спорят с ответом за внимание. Состояние читается и с экрана, и из дерева UI Automation (в имени строки есть статус).
    /// </summary>
    internal sealed class ToolRow : Border
    {
        private readonly ContentControl _state = new ContentControl { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _title = new TextBlock { FontFamily = UiKit.Mono, FontSize = Ui.Small, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _status = new TextBlock { FontSize = Ui.Small, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        private Ellipse _pulse;

        public ToolRow(string title, string status)
        {
            CornerRadius = new CornerRadius(6);
            Padding = new Thickness(0, 3, 10, 3);
            Margin = new Thickness(0, 1, 0, 1);
            HorizontalAlignment = HorizontalAlignment.Left;
            MaxWidth = 680;
            Background = Brushes.Transparent;

            _title.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
            _status.SetResourceReference(TextBlock.ForegroundProperty, "Faint");
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _state.Margin = new Thickness(0, 0, 8, 0);
            Grid.SetColumn(_title, 1);
            Grid.SetColumn(_status, 2);
            grid.Children.Add(_state);
            grid.Children.Add(_title);
            grid.Children.Add(_status);
            Child = grid;
            Update(title, status);
        }

        /// <summary>Подпись без статуса: по ней строку находят автотесты и подсказка.</summary>
        public string Label { get; private set; }

        public void Update(string title, string status)
        {
            Label = string.IsNullOrWhiteSpace(title) ? Loc.T("инструмент") : title;
            _title.Text = Label;
            var statusText = ChatTexts.ToolStatus(status);
            // Готовый вызов не подписывается: галочка уже всё сказала. Остальные состояния словом, чтобы их не нужно было угадывать по цвету.
            _status.Text = status == "completed" ? "" : statusText;
            _status.Visibility = status == "completed" ? Visibility.Collapsed : Visibility.Visible;
            ToolTip = UiKit.Tip(Label);
            AutomationProperties.SetName(this, Label + ", " + statusText);

            StopPulse();
            _title.SetResourceReference(TextBlock.ForegroundProperty, status == "failed" || status == "declined" ? "Faint" : "Muted");
            switch (status)
            {
                case "completed":
                    _state.Content = Icons.Create("check", 14, "Success", 1.9);
                    break;
                case "failed":
                    _state.Content = Icons.Create("close", 13, "Danger", 1.9);
                    break;
                case "declined":
                    _state.Content = Icons.Create("close", 13, "Faint", 1.9);
                    break;
                default:
                    _pulse = new Ellipse { Width = 7, Height = 7, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                    _pulse.SetResourceReference(Shape.FillProperty, "Accent");
                    _state.Content = _pulse;
                    if (Ui.Animations)
                        _pulse.BeginAnimation(OpacityProperty, new DoubleAnimation(0.25, 1, TimeSpan.FromMilliseconds(650)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
                    break;
            }
            _status.SetResourceReference(TextBlock.ForegroundProperty, status == "failed" ? "Danger" : "Faint");
        }

        private void StopPulse()
        {
            if (_pulse == null)
                return;
            _pulse.BeginAnimation(OpacityProperty, null);
            _pulse = null;
        }
    }

    /// <summary>Три мигающие точки: агент работает, но текста ответа ещё нет.</summary>
    internal sealed class ThinkingDots : StackPanel
    {
        public ThinkingDots()
        {
            Orientation = Orientation.Horizontal;
            Margin = new Thickness(2, 10, 0, 10);
            HorizontalAlignment = HorizontalAlignment.Left;
            for (var i = 0; i < 3; i++)
            {
                var dot = new Ellipse { Width = 6, Height = 6, Margin = new Thickness(0, 0, 6, 0) };
                dot.SetResourceReference(Shape.FillProperty, "Faint");
                if (Ui.Animations)
                {
                    dot.BeginAnimation(OpacityProperty, new DoubleAnimation(0.2, 1, TimeSpan.FromMilliseconds(600))
                    {
                        AutoReverse = true,
                        RepeatBehavior = RepeatBehavior.Forever,
                        BeginTime = TimeSpan.FromMilliseconds(i * 180),
                    });
                }
                Children.Add(dot);
            }
        }
    }

    /// <summary>Буфер обмена Windows бывает занят другой программой: тогда копирование тихо не выполняется, а не роняет окно.</summary>
    internal static class Clipboard2
    {
        public static bool TrySetText(string text)
        {
            try
            {
                Clipboard.SetText(text ?? "");
                return true;
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                return false;
            }
        }
    }

    internal static class MessageFactory
    {
        /// <summary>Реплика пользователя: пузырь справа. Текст в поле только для чтения, чтобы его можно было выделить и скопировать.</summary>
        public static UIElement User(string text)
        {
            var box = new TextBox
            {
                Text = text,
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                FontSize = Ui.Message,
            }.Styled("BareTextBox");
            AutomationProperties.SetAutomationId(box, UiIds.UserMessage);
            // Реплика пользователя начинает новый ход: над ней больший отступ, чем между частями ответа.
            return new Border
            {
                CornerRadius = new CornerRadius(Ui.RadiusPanel),
                Padding = new Thickness(14, 10, 14, 10),
                Margin = new Thickness(0, 22, 0, 8),
                HorizontalAlignment = HorizontalAlignment.Right,
                MaxWidth = 560,
                Child = box,
            }.Themed(Border.BackgroundProperty, "Bubble");
        }

        public static UIElement Error(string text)
        {
            var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = Ui.Body }.Themed(TextBlock.ForegroundProperty, "Text");
            AutomationProperties.SetAutomationId(block, UiIds.ErrorMessage);
            var icon = Icons.Create("warning", 16, "Danger");
            icon.VerticalAlignment = VerticalAlignment.Top;
            icon.Margin = new Thickness(0, 1, 10, 0);
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(block, 1);
            row.Children.Add(icon);
            row.Children.Add(block);
            return new Border
            {
                CornerRadius = new CornerRadius(Ui.RadiusControl),
                Padding = new Thickness(13, 10, 13, 10),
                Margin = new Thickness(0, 8, 0, 8),
                Child = row,
            }.Themed(Border.BackgroundProperty, "DangerSoft");
        }

        /// <summary>Служебная строка: смена режима, прерванный ответ, остановка.</summary>
        public static UIElement Notice(string text) => new TextBlock
        {
            Text = text,
            TextWrapping = TextWrapping.Wrap,
            FontSize = Ui.Small,
            LineHeight = 18,
            Margin = new Thickness(0, 6, 0, 6),
        }.Themed(TextBlock.ForegroundProperty, "Muted");
    }
}
