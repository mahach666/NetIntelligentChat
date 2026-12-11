using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace NetIntelligentChat.Wpf
{
    /// <summary>
    /// Заголовок окон настроек и диалогов в цвет темы. Без этого в тёмной теме над тёмным окном остаётся белая системная полоса:
    /// самый заметный признак «тёмная тема не доделана». На Windows 10 1809 и новее включается тёмный заголовок, на Windows 11 (сборка 22000+)
    /// ещё и цвет полосы берётся из палитры чата. Старые версии и сбой вызова ничего не ломают: заголовок остаётся системным.
    /// </summary>
    internal static class TitleBar
    {
        private const int UseImmersiveDarkMode = 20;
        private const int UseImmersiveDarkModeBeforeBuild18985 = 19;
        private const int CaptionColor = 35;
        private const int TextColor = 36;

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        /// <summary>Подключает окно к теме: при показе и при каждой смене темы заголовок перекрашивается.</summary>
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
                // Нет dwmapi или окно уже закрыто: заголовок остаётся системным.
            }
        }

        private static int ColorRef(string key)
        {
            var color = ((SolidColorBrush)ChatTheme.Resources[key]).Color;
            return color.R | (color.G << 8) | (color.B << 16);
        }
    }
}
