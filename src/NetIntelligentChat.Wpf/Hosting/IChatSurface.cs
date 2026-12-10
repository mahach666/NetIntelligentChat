using System.Windows;

namespace NetIntelligentChat.Wpf.Hosting
{
    /// <summary>
    /// Где приложение показывает чат: вкладка клиента Pilot, панель Revit, обычное окно. Реализует хозяин.
    /// Чат вызывает члены только из UI-потока.
    /// </summary>
    internal interface IChatSurface
    {
        /// <summary>Открыта ли уже вкладка (окно) с таким названием. Если приложение не ответило, вернуть false.</summary>
        bool IsOpen(string title);

        /// <summary>Делает уже открытую вкладку активной.</summary>
        void Activate(string title);

        /// <summary>Открывает вкладку с видом чата. <see cref="System.InvalidOperationException"/>: вид уже размещён в другом месте, чат создаст новый.</summary>
        void Open(string title, FrameworkElement view);
    }
}
