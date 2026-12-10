using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NetIntelligentChat.Core.Settings;

namespace NetIntelligentChat.Core.Tools
{
    /// <summary>
    /// Правила доступа к файлам: путь должен лежать внутри разрешённой папки, без обходов через «..», ссылок и junction,
    /// и вне служебных папок чата (там настройки и история). Отвечает на вопрос «можно ли агенту трогать этот путь».
    /// </summary>
    public sealed class FolderPolicy
    {
        private static readonly bool CaseInsensitive = Path.DirectorySeparatorChar == '\\';
        private static readonly StringComparison Comparison = CaseInsensitive ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        private readonly IReadOnlyList<FolderGrant> _grants;
        private readonly IReadOnlyList<string> _denied;

        public FolderPolicy(IEnumerable<FolderGrant> grants, IEnumerable<string> deniedFolders = null)
        {
            _grants = (grants ?? Enumerable.Empty<FolderGrant>())
                .Where(g => !string.IsNullOrWhiteSpace(g?.Path))
                .Select(g => new FolderGrant { Path = Normalize(g.Path), Write = g.Write })
                .ToList();
            _denied = (deniedFolders ?? Enumerable.Empty<string>()).Where(d => !string.IsNullOrWhiteSpace(d)).Select(Normalize).ToList();
        }

        public bool HasFolders => _grants.Count > 0;

        public IReadOnlyList<FolderGrant> Grants => _grants;

        /// <summary>Приводит путь к полному виду. Относительный путь считается от первой разрешённой папки.</summary>
        public string Resolve(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new ToolFailure("Не указан путь.");
            if (_grants.Count == 0)
                throw new ToolFailure("Доступ к файлам не настроен: не указано ни одной папки.");
            var text = path.Trim();
            try
            {
                var full = Path.IsPathRooted(text) ? Path.GetFullPath(text) : Path.GetFullPath(Path.Combine(_grants[0].Path, text));
                return full.Length > 3 ? full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) : full;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                throw new ToolFailure("Некорректный путь: " + path);
            }
        }

        /// <summary>Проверяет путь и возвращает его разрешение. <paramref name="write"/>: нужна ли запись.</summary>
        public string Authorize(string path, bool write)
        {
            var full = Resolve(path);
            if (_denied.Any(d => IsInside(full, d)))
                throw new ToolFailure("Эта папка служебная и агенту недоступна: " + full);

            var grant = _grants.Where(g => IsInside(full, g.Path)).OrderByDescending(g => g.Path.Length).FirstOrDefault();
            if (grant == null)
            {
                throw new ToolFailure("Путь вне разрешённых папок: " + full + ". Разрешены: " + string.Join("; ", _grants.Select(g => g.Path)) + ".");
            }
            if (write && !grant.Write)
                throw new ToolFailure("В папке «" + grant.Path + "» запись не разрешена (только чтение). Пользователь может разрешить её в настройках чата.");

            RejectLinks(grant.Path, full);
            return full;
        }

        public static bool IsInside(string path, string folder)
        {
            if (string.Equals(path, folder, Comparison))
                return true;
            var prefix = folder.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal) ? folder : folder + Path.DirectorySeparatorChar;
            return path.StartsWith(prefix, Comparison);
        }

        private static string Normalize(string path)
        {
            var full = Path.GetFullPath(path.Trim());
            return full.Length > 3 ? full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) : full;
        }

        /// <summary>Символьные ссылки и junction внутри разрешённой папки могут вести наружу, поэтому по ним не ходим.</summary>
        private static void RejectLinks(string root, string full)
        {
            var current = full;
            while (current != null && current.Length > root.Length && IsInside(current, root))
            {
                try
                {
                    if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                        throw new ToolFailure("Путь содержит ссылку (symlink или junction), по ним агент не ходит: " + current);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    throw new ToolFailure("Нет доступа к пути: " + current);
                }
                current = Path.GetDirectoryName(current);
            }
        }
    }
}
