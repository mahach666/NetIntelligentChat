using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using NetIntelligentChat.Core.Localization;

namespace NetIntelligentChat.Wpf
{
    /// <summary>Small dialogs in the common styling instead of system message boxes: a Yes / No question and a single-line input.</summary>
    internal abstract class ThemedDialog : Window
    {
        /// <param name="ownerHandle">The native window to belong to when the chat sits in a host without WPF windows; otherwise the dialog could open behind it.</param>
        protected ThemedDialog(Window owner, string title, IntPtr ownerHandle = default(IntPtr))
        {
            Title = title;
            Owner = owner;
            if (owner == null && ownerHandle != IntPtr.Zero)
                new WindowInteropHelper(this) { Owner = ownerHandle };
            SizeToContent = SizeToContent.WidthAndHeight;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            WindowStartupLocation = owner != null || ownerHandle != IntPtr.Zero ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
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
        private ConfirmDialog(Window owner, string title, string message, string yes, string no, bool danger, bool safeDefault, IntPtr ownerHandle) : base(owner, title, ownerHandle)
        {
            var yesButton = DialogButton(yes, true, isDefault: !safeDefault, isCancel: no == null);
            if (danger)
                yesButton.Styled("DangerButton");
            yesButton.Click += (s, e) => DialogResult = true;
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
            if (no != null)
            {
                var noButton = DialogButton(no, false, isDefault: safeDefault, isCancel: true);
                buttons.Children.Add(noButton);
                if (safeDefault)
                    Loaded += (s, e) => noButton.Focus();
            }
            buttons.Children.Add(yesButton);

            var root = new StackPanel { Margin = new Thickness(24, 22, 24, 20), MinWidth = 360, MaxWidth = 480 };
            root.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, FontSize = Ui.Message });
            root.Children.Add(buttons);
            Content = root;
        }

        /// <param name="danger">The answer cannot be undone or opens a lot: a red button, and Enter means “Cancel”.</param>
        /// <param name="safeDefault">Enter means “Cancel” without the red button.</param>
        public static bool Ask(Window owner, string title, string message, string yes = null, string no = null, bool danger = false, bool safeDefault = false, IntPtr ownerHandle = default(IntPtr)) =>
            new ConfirmDialog(owner, title, message, yes ?? Loc.T("Yes"), no ?? Loc.T("Cancel"), danger, danger || safeDefault, ownerHandle).ShowDialog() == true;

        /// <summary>A message with one button.</summary>
        public static void Notify(Window owner, string title, string message) =>
            new ConfirmDialog(owner, title, message, Loc.T("OK"), null, danger: false, safeDefault: false, ownerHandle: IntPtr.Zero).ShowDialog();
    }

    /// <summary>A window with a single input line: renaming a chat.</summary>
    internal sealed class TextPrompt : ThemedDialog
    {
        private readonly TextBox _box = new TextBox { Margin = new Thickness(0, 10, 0, 0), MinWidth = 380 };

        private TextPrompt(Window owner, string title, string label, string initial, IntPtr ownerHandle) : base(owner, title, ownerHandle)
        {
            _box.Text = initial ?? "";
            var ok = DialogButton(Loc.T("Save"), true, isDefault: true);
            ok.Click += (s, e) => DialogResult = true;
            var cancel = DialogButton(Loc.T("Cancel"), false, isCancel: true);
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

        /// <summary>Returns the typed text, or null if the user declined.</summary>
        public static string Ask(Window owner, string title, string label, string initial, IntPtr ownerHandle = default(IntPtr))
        {
            var window = new TextPrompt(owner, title, label, initial, ownerHandle);
            return window.ShowDialog() == true && !string.IsNullOrWhiteSpace(window._box.Text) ? window._box.Text.Trim() : null;
        }
    }
}
