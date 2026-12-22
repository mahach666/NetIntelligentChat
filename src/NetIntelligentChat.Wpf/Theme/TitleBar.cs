using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace NetIntelligentChat.Wpf
{
    /// <summary>
    /// The title bar of the settings windows and dialogs in the theme's color. Without this, in the dark theme a white system strip stays above a dark window:
    /// the most visible sign that "the dark theme is unfinished". On Windows 10 1809 and newer a dark title bar is turned on, on Windows 11 (build 22000+)
    /// the strip's color is also taken from the chat's palette. Old versions and a failed call break nothing: the title bar stays the system one.
    /// </summary>
    internal static class TitleBar
    {
        private const int UseImmersiveDarkMode = 20;
        private const int UseImmersiveDarkModeBeforeBuild18985 = 19;
        private const int CaptionColor = 35;
        private const int TextColor = 36;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        private const int GwlStyle = -16;
        private const int WsMinimizeBox = 0x20000;

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hwnd, int index);

        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hwnd, int index, int value);

        /// <summary>Removes the minimise button but keeps the window resizable (WPF has no ResizeMode for that).</summary>
        public static void RemoveMinimize(Window window) => window.SourceInitialized += (s, e) =>
        {
            var handle = new WindowInteropHelper(window).Handle;
            SetWindowLong(handle, GwlStyle, GetWindowLong(handle, GwlStyle) & ~WsMinimizeBox);
        };

        /// <summary>Attaches a window to the theme: the title bar is recolored when shown and on every theme change.</summary>
        public static void Follow(Window window)
        {
            EventHandler changed = null;
            window.SourceInitialized += (s, e) =>
            {
                Apply(window);
                changed = (sender, args) => window.Dispatcher.BeginInvoke(new Action(() => Apply(window)));
                ChatTheme.Changed += changed;
            };
            window.Closed += (s, e) =>
            {
                if (changed != null)
                    ChatTheme.Changed -= changed;
            };
        }

        private static void Apply(Window window)
        {
            try
            {
                var handle = new WindowInteropHelper(window).Handle;
                if (handle == IntPtr.Zero)
                    return;
                var dark = ChatTheme.IsDark ? 1 : 0;
                if (DwmSetWindowAttribute(handle, UseImmersiveDarkMode, ref dark, sizeof(int)) != 0)
                    DwmSetWindowAttribute(handle, UseImmersiveDarkModeBeforeBuild18985, ref dark, sizeof(int));
                var background = ColorRef("Bg");
                var text = ColorRef("Text");
                DwmSetWindowAttribute(handle, CaptionColor, ref background, sizeof(int));
                DwmSetWindowAttribute(handle, TextColor, ref text, sizeof(int));
            }
            catch (Exception ex) when (ex is DllNotFoundException || ex is EntryPointNotFoundException || ex is InvalidOperationException)
            {
                // There is no dwmapi or the window is already closed: the title bar stays the system one.
            }
        }

        private static int ColorRef(string key)
        {
            var color = ((SolidColorBrush)ChatTheme.Resources[key]).Color;
            return color.R | (color.G << 8) | (color.B << 16);
        }
    }
}
