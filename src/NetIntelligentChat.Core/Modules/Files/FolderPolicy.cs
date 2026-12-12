using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NetIntelligentChat.Core.Settings;

namespace NetIntelligentChat.Core.Tools
{
    /// <summary>
    /// File access rules: the path must lie inside an allowed folder, with no detours through "..", links and junctions,
    /// and outside the chat's service folders (the settings and the history). Answers the question "may the agent touch this path".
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

        /// <summary>Brings a path to its full form. A relative path is counted from the first allowed folder.</summary>
        public string Resolve(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new ToolFailure("No path given.");
            if (_grants.Count == 0)
                throw new ToolFailure("File access is not set up: no folder is specified.");
            var text = path.Trim();
            try
            {
                var full = Path.IsPathRooted(text) ? Path.GetFullPath(text) : Path.GetFullPath(Path.Combine(_grants[0].Path, text));
                return full.Length > 3 ? full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) : full;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                throw new ToolFailure("Invalid path: " + path);
            }
        }

        /// <summary>Checks a path and returns its resolution. <paramref name="write"/>: whether writing is needed.</summary>
        public string Authorize(string path, bool write)
        {
            var full = Resolve(path);
            if (_denied.Any(d => IsInside(full, d)))
                throw new ToolFailure("This folder is a service folder and is unavailable to the agent: " + full);

            var grant = _grants.Where(g => IsInside(full, g.Path)).OrderByDescending(g => g.Path.Length).FirstOrDefault();
            if (grant == null)
            {
                throw new ToolFailure("The path is outside the allowed folders: " + full + ". Allowed: " + string.Join("; ", _grants.Select(g => g.Path)) + ".");
            }
            if (write && !grant.Write)
                throw new ToolFailure("Writing is not allowed in the folder “" + grant.Path + "” (read only). The user can allow it in the chat settings.");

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

        /// <summary>Symbolic links and junctions inside an allowed folder may lead outside, so they are not followed.</summary>
        private static void RejectLinks(string root, string full)
        {
            var current = full;
            while (current != null && current.Length > root.Length && IsInside(current, root))
            {
                try
                {
                    if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                        throw new ToolFailure("The path contains a link (symlink or junction); the agent does not follow them: " + current);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    throw new ToolFailure("No access to the path: " + current);
                }
                current = Path.GetDirectoryName(current);
            }
        }
    }
}
