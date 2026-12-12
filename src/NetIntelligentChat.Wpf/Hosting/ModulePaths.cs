using System;
using System.IO;

namespace NetIntelligentChat.Wpf.Hosting
{
    internal static class ModulePaths
    {
        /// <summary>The folder the application loaded the chat assembly from. Location can be empty when loaded from memory, then CodeBase is used.</summary>
        public static string Directory()
        {
            var assembly = typeof(ModulePaths).Assembly;
            try
            {
                if (!string.IsNullOrEmpty(assembly.Location))
                    return Path.GetDirectoryName(assembly.Location);
            }
            catch (NotSupportedException)
            {
            }
#if NETFRAMEWORK
            // Shadow-copied or byte-loaded assemblies have no Location; CodeBase still points at the original file.
            try
            {
                return Path.GetDirectoryName(new Uri(assembly.CodeBase).LocalPath);
            }
            catch (Exception ex) when (ex is UriFormatException || ex is NotSupportedException)
            {
                return AppDomain.CurrentDomain.BaseDirectory;
            }
#else
            return AppDomain.CurrentDomain.BaseDirectory;
#endif
        }

        /// <summary>The bridge for external engines lies in the bridge subfolder; with a manual layout it may also be next to the assembly.</summary>
        public static string Bridge(string fileName = "nic-bridge.exe")
        {
            var directory = Directory();
            var inSubfolder = Path.Combine(directory, "bridge", fileName);
            return File.Exists(inSubfolder) ? inSubfolder : Path.Combine(directory, fileName);
        }
    }
}
