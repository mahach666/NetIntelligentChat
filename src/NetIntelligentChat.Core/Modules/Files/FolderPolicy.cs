using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NetIntelligentChat.Core.Settings;

namespace NetIntelligentChat.Core.Tools
{
    /// <summary>
    /// Asks the user to allow one more folder, in the middle of a tool call. The answer is a grant that now covers the folder;
    /// a refusal is a <see cref="ToolFailure"/> with <see cref="ToolFailure.Declined"/>.
    /// </summary>
    public interface IFolderRequester
    {
        Task<FolderGrant> RequestAsync(string folder, bool write, CancellationToken cancellation);
    }

    /// <summary>
    /// File access rules: the path must lie inside an allowed folder, with no detours through "..", links and junctions,
    /// and outside the chat's service folders (the settings and the history). Answers the question "may the agent touch this path".
    /// With <see cref="ReadAnywhere"/> any folder may be read; with a requester a path outside the list is not refused at once:
    /// <see cref="AuthorizeAsync"/> first asks the user.
    /// </summary>
    public sealed class FolderPolicy
    {
        private static readonly bool CaseInsensitive = Path.DirectorySeparatorChar == '\\';
        private static readonly StringComparison Comparison = CaseInsensitive ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        private readonly IFolderRequester _requester;
        private readonly IReadOnlyList<string> _denied;
        private IReadOnlyList<FolderGrant> _grants;

        public FolderPolicy(IEnumerable<FolderGrant> grants, IEnumerable<string> deniedFolders = null, bool readAnywhere = false, IFolderRequester requester = null)
        {
            _grants = Merge(Enumerable.Empty<FolderGrant>(), grants);
            _denied = (deniedFolders ?? Enumerable.Empty<string>()).Where(d => !string.IsNullOrWhiteSpace(d)).Select(Normalize).ToList();
            ReadAnywhere = readAnywhere;
            _requester = requester;
        }

        /// <summary>The folder list is not empty.</summary>
        public bool HasFolders => _grants.Count > 0;

        /// <summary>Any folder may be read (writing still needs a grant with the write right).</summary>
        public bool ReadAnywhere { get; }

        /// <summary>A path outside the list makes <see cref="AuthorizeAsync"/> ask the user instead of refusing.</summary>
        public bool CanAsk => _requester != null;

        /// <summary>Some file access is possible: there are folders, or reading is allowed everywhere, or the user will be asked.</summary>
        public bool IsUsable => HasFolders || ReadAnywhere || CanAsk;

        public IReadOnlyList<FolderGrant> Grants => _grants;

        /// <summary>Brings a path to its full form. A relative path is counted from the first allowed folder.</summary>
        public string Resolve(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
                throw new ToolFailure("No path given.");
            var text = path.Trim();
            if (_grants.Count == 0 && !Path.IsPathRooted(text))
                throw new ToolFailure("A full path is needed (for example C:\\Users\\Name\\Documents): no folder is allowed yet, so “" + path + "” has nothing to be counted from.");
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

        /// <summary>Checks a path and returns its resolution. <paramref name="write"/>: whether writing is needed. Never asks the user.</summary>
        public string Authorize(string path, bool write)
        {
            var full = Resolve(path);
            var verdict = Check(full, write, out var grant);
            if (verdict != Verdict.Allowed)
                throw Refusal(verdict, full, write);
            if (grant != null && !(ReadAnywhere && !write))
                RejectLinks(grant.Path, full);
            return full;
        }

        /// <summary>
        /// The same check, but a path outside the allowed folders makes the policy ask the user (if it has a requester) and, if they agree,
        /// use the folder from then on. <paramref name="pathIsFolder"/>: the path is a folder even if it does not exist yet (the user is asked about it,
        /// not about its parent).
        /// </summary>
        public async Task<string> AuthorizeAsync(string path, bool write, CancellationToken cancellation = default(CancellationToken), bool pathIsFolder = false)
        {
            var full = Resolve(path);
            var verdict = Check(full, write, out _);
            if (verdict == Verdict.Allowed || verdict == Verdict.Service || _requester == null)
                return Authorize(path, write);

            var folder = pathIsFolder || Directory.Exists(full) ? full : (Path.GetDirectoryName(full) ?? full);
            var granted = await _requester.RequestAsync(folder, write, cancellation).ConfigureAwait(false);
            if (granted == null || string.IsNullOrWhiteSpace(granted.Path))
                throw Refusal(verdict, full, write);
            _grants = Merge(_grants, new[] { granted });
            return Authorize(path, write);
        }

        public static bool IsInside(string path, string folder)
        {
            if (string.Equals(path, folder, Comparison))
                return true;
            var prefix = folder.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal) ? folder : folder + Path.DirectorySeparatorChar;
            return path.StartsWith(prefix, Comparison);
        }

        /// <summary>A folder path in the form the policy compares: full, without a trailing separator.</summary>
        public static string Normalized(string path) => Normalize(path);

        private enum Verdict
        {
            Allowed,
            Service,
            Outside,
            ReadOnlyFolder,
        }

        private Verdict Check(string full, bool write, out FolderGrant grant)
        {
            grant = null;
            if (_denied.Any(d => IsInside(full, d)))
                return Verdict.Service;
            grant = _grants.Where(g => IsInside(full, g.Path)).OrderByDescending(g => g.Path.Length).FirstOrDefault();
            if (!write && ReadAnywhere)
                return Verdict.Allowed;
            if (grant == null)
                return Verdict.Outside;
            return write && !grant.Write ? Verdict.ReadOnlyFolder : Verdict.Allowed;
        }

        private ToolFailure Refusal(Verdict verdict, string full, bool write)
        {
            switch (verdict)
            {
                case Verdict.Service:
                    return new ToolFailure("This folder is a service folder and is unavailable to the agent: " + full);
                case Verdict.ReadOnlyFolder:
                {
                    var grant = _grants.Where(g => IsInside(full, g.Path)).OrderByDescending(g => g.Path.Length).First();
                    return new ToolFailure("Writing is not allowed in the folder “" + grant.Path + "” (read only). The user can allow it in the chat settings (Access → Files: the folder with “; write”).");
                }
                default:
                    if (write && ReadAnywhere)
                        return new ToolFailure("Reading is allowed in any folder, but changing files needs a folder with the write right, and " + full + " is not in the list. The user can add it in the chat settings (Access → Files: the folder with “; write”).");
                    if (_grants.Count == 0 && !ReadAnywhere)
                        return new ToolFailure("File access is on, but no folder is allowed yet, so “" + full + "” cannot be " + (write ? "changed" : "read") + ". The user can add the folder in the chat settings (Access → Files)" + (write ? "." : " or allow reading any folder there."));
                    return new ToolFailure("The path is outside the allowed folders: " + full + ". Allowed: " + (_grants.Count == 0 ? "none" : string.Join("; ", _grants.Select(g => g.Path))) +
                                           (ReadAnywhere ? " (and reading any folder)" : "") + ". The user can add the folder in the chat settings (Access → Files)" + (write || ReadAnywhere ? "." : " or allow reading any folder there."));
            }
        }

        /// <summary>The same folder written two ways (case, a trailing slash) counts once; the write right of any copy wins.</summary>
        private static IReadOnlyList<FolderGrant> Merge(IEnumerable<FolderGrant> existing, IEnumerable<FolderGrant> added)
        {
            var result = new List<FolderGrant>();
            foreach (var grant in existing.Concat(added ?? Enumerable.Empty<FolderGrant>()))
            {
                if (string.IsNullOrWhiteSpace(grant?.Path))
                    continue;
                var path = Normalize(grant.Path);
                var same = result.FirstOrDefault(g => string.Equals(g.Path, path, Comparison));
                if (same == null)
                    result.Add(new FolderGrant { Path = path, Write = grant.Write });
                else if (grant.Write)
                    same.Write = true;
            }
            return result;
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
