using System;
using System.Windows;
using System.Windows.Controls;
using NetIntelligentChat.Core.Extensibility;
using NetIntelligentChat.Wpf.Hosting;

namespace NetIntelligentChat.Demo
{
    /// <summary>Место показа чата в пробном приложении: единственное окно.</summary>
    internal sealed class WindowSurface : IChatSurface
    {
        private readonly Window _window;
        private bool _open;

        public WindowSurface(Window window)
        {
            _window = window;
            window.Closed += (s, e) => _open = false;
        }

        public bool IsOpen(string title) => _open;

        public void Activate(string title) => _window.Activate();

        public void Open(string title, FrameworkElement view)
        {
            _window.Title = title;
            _window.Content = view;
            _open = true;
            _window.Show();
            _window.Activate();
        }
    }

    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
            var window = new Window { Width = 1100, Height = 760, MinWidth = 640, MinHeight = 480, WindowStartupLocation = WindowStartupLocation.CenterScreen };
            app.MainWindow = window;
            // Подключаемый модуль приложения: одна строка при запуске. Пользователь включает его в настройках чата.
            ChatToolSources.Register(new DemoToolSource());
            var host = DemoChat.Create(app.Dispatcher, new WindowSurface(window));
            host.OpenChat();
            app.Run();
            host.Dispose();
        }
    }
}
