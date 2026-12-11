using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NetIntelligentChat.Core.Localization;

namespace NetIntelligentChat.Wpf
{
    /// <summary>Небольшие диалоги в общем оформлении вместо системных окон сообщений: вопрос «Да / Нет» и ввод одной строки.</summary>
    internal abstract class ThemedDialog : Window
    {
        protected ThemedDialog(Window owner, string title)
        {
            Title = title;
            Owner = owner;
            SizeToContent = SizeToContent.WidthAndHeight;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
            FontFamily = UiKit.Font;
            FontSize = Ui.Body;
            ChatTheme.Attach(this);
            this.Themed(BackgroundProperty, "Bg");
            SetResourceReference(ForegroundProperty, "Text");
            TitleBar.Follow(this);
        }

        protected static Button DialogButton(string text, bool primary, bool isDefault = false, bool isCancel = false)
        {
            var button = new Button { Content = text, MinWidth = 96, Margin = new Thickness(8, 0, 0, 0), IsDefault = isDefault, IsCancel = isCancel };
            if (primary)
                button.Styled("PrimaryButton");
            return button;
        }
    }

    internal sealed class ConfirmDialog : ThemedDialog
    {
        private ConfirmDialog(Window owner, string title, string message, string yes, string no, bool danger) : base(owner, title)
        {
            var yesButton = DialogButton(yes, true, isDefault: true);
            if (danger)
                yesButton.Styled("DangerButton");
            yesButton.Click += (s, e) => DialogResult = true;
            var noButton = DialogButton(no, false, isCancel: true);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
            buttons.Children.Add(noButton);
            buttons.Children.Add(yesButton);

            var root = new StackPanel { Margin = new Thickness(24, 22, 24, 20), MinWidth = 360, MaxWidth = 480 };
            root.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, FontSize = Ui.Message });
            root.Children.Add(buttons);
            Content = root;
        }

        public static bool Ask(Window owner, string title, string message, string yes = null, string no = null, bool danger = false) =>
            new ConfirmDialog(owner, title, message, yes ?? Loc.T("Да"), no ?? Loc.T("Отмена"), danger).ShowDialog() == true;
    }

    /// <summary>Окно с одной строкой ввода: переименование чата.</summary>
    internal sealed class TextPrompt : ThemedDialog
    {
        private readonly TextBox _box = new TextBox { Margin = new Thickness(0, 10, 0, 0), MinWidth = 380 };

        private TextPrompt(Window owner, string title, string label, string initial) : base(owner, title)
        {
            _box.Text = initial ?? "";
            var ok = DialogButton(Loc.T("Сохранить"), true, isDefault: true);
            ok.Click += (s, e) => DialogResult = true;
            var cancel = DialogButton(Loc.T("Отмена"), false, isCancel: true);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
            buttons.Children.Add(cancel);
            buttons.Children.Add(ok);

            var root = new StackPanel { Margin = new Thickness(24, 22, 24, 20) };
            root.Children.Add(new TextBlock { Text = label, FontSize = Ui.Message });
            root.Children.Add(_box);
            root.Children.Add(buttons);
            Content = root;
            Loaded += (s, e) =>
            {
                _box.Focus();
                _box.SelectAll();
            };
        }

        /// <summary>Возвращает введённый текст или null, если пользователь отказался.</summary>
        public static string Ask(Window owner, string title, string label, string initial)
        {
            var window = new TextPrompt(owner, title, label, initial);
            return window.ShowDialog() == true && !string.IsNullOrWhiteSpace(window._box.Text) ? window._box.Text.Trim() : null;
        }
    }
}
