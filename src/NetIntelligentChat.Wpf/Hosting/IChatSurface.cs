using System.Windows;

namespace NetIntelligentChat.Wpf.Hosting
{
    /// <summary>
    /// Where the application shows the chat: a host client tab, a Revit panel, an ordinary window. Implemented by the host.
    /// The chat calls the members only from the UI thread.
    /// </summary>
    internal interface IChatSurface
    {
        /// <summary>Whether a tab (window) with that title is already open. If the application did not answer, return false.</summary>
        bool IsOpen(string title);

        /// <summary>Makes an already open tab active.</summary>
        void Activate(string title);

        /// <summary>Opens a tab with the chat view. <see cref="System.InvalidOperationException"/>: the view is already placed elsewhere, the chat will create a new one.</summary>
        void Open(string title, FrameworkElement view);
    }
}
