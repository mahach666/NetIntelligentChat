using System;
using System.ComponentModel;
using System.Diagnostics;

namespace NetIntelligentChat.Wpf.Modules
{
    /// <summary>Opens an address in the user's default browser (the sign-in page of a provider).</summary>
    internal static class BrowserLauncher
    {
        /// <summary>Opens a web address. Anything that is not http or https is refused: the shell would run it as a program or a document.</summary>
        public static bool Open(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
                return false;
            try
            {
                Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
                return true;
            }
            catch (Exception ex) when (ex is Win32Exception || ex is InvalidOperationException)
            {
                return false;
            }
        }
    }
}
