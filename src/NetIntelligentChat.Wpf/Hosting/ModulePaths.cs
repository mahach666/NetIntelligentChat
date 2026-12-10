using System;
using System.IO;

namespace NetIntelligentChat.Wpf.Hosting
{
    internal static class ModulePaths
    {
        /// <summary>Папка, из которой приложение загрузило сборку чата. Location бывает пустым при загрузке из памяти, тогда берём CodeBase.</summary>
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
            try
            {
                return Path.GetDirectoryName(new Uri(assembly.CodeBase).LocalPath);
            }
            catch (Exception ex) when (ex is UriFormatException || ex is NotSupportedException)
            {
                return AppDomain.CurrentDomain.BaseDirectory;
            }
        }

        /// <summary>Мост для внешних движков лежит в подпапке bridge, при ручной раскладке допускаем рядом со сборкой.</summary>
        public static string Bridge(string fileName = "nic-bridge.exe")
        {
            var directory = Directory();
            var inSubfolder = Path.Combine(directory, "bridge", fileName);
            return File.Exists(inSubfolder) ? inSubfolder : Path.Combine(directory, fileName);
        }
    }
}
