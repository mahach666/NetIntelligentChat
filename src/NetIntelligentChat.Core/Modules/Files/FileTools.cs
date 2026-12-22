using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Host;
using static NetIntelligentChat.Core.Tools.ToolArgs;
using NetIntelligentChat.Core.Localization;

namespace NetIntelligentChat.Core.Tools
{
    /// <summary>Decodes a bounded file snapshot after folder authorization. Never opens a path.</summary>
    public interface IFilePreview
    {
        string Description { get; }
        bool Supports(string extension);
        Task<McpToolResult> ReadAsync(string name, byte[] data, int page, CancellationToken cancellation);
    }

    /// <summary>
    /// The agent's file tools: list, read, search, write and edit text files in the allowed folders.
    /// Writing happens only in the "Ask first" mode, in folders with write permission and after a card that describes the change.
    /// </summary>
    public sealed class FileTools : IMcpToolProvider, IToolDescriber
    {
        private const int MaxListEntries = 300;
        private const int MaxSearchMatches = 100;
        private const int MaxSearchFiles = 3000;
        private const long MaxSearchFileBytes = 2 * 1024 * 1024;
        private const int PreviewLines = 8;
        private static readonly TimeSpan ConfirmTimeout = TimeSpan.FromMinutes(2);
        private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);

        private readonly IFilePreview _preview;
        private readonly Func<FolderPolicy> _policy;
        private readonly WriteModeSwitch _mode;
        private readonly IConfirmationService _confirmations;
        private readonly int _maxReadBytes;
        private readonly Action<string, object> _log;
        private readonly IReadOnlyList<McpToolDefinition> _all;

        public FileTools(FolderPolicy policy, WriteModeSwitch mode, IConfirmationService confirmations, int maxReadKb = 256, Action<string, object> log = null)
            : this(PolicyOf(policy), mode, confirmations, maxReadKb, log)
        {
        }

        /// <param name="policy">
        /// Gives the rules for one call (read on every call, so changed settings and folders the user allowed a moment ago apply at once);
        /// null means that file access was switched off in the meantime.
        /// </param>
        public FileTools(Func<FolderPolicy> policy, WriteModeSwitch mode, IConfirmationService confirmations, int maxReadKb = 256, Action<string, object> log = null)
            : this(policy, mode, confirmations, maxReadKb, log, null)
        {
        }

        public FileTools(Func<FolderPolicy> policy, WriteModeSwitch mode, IConfirmationService confirmations, int maxReadKb,
            Action<string, object> log, IFilePreview preview)
        {
            _preview = preview;
            _policy = policy ?? throw new ArgumentNullException(nameof(policy));
            _mode = mode ?? throw new ArgumentNullException(nameof(mode));
            _confirmations = confirmations ?? throw new ArgumentNullException(nameof(confirmations));
            _maxReadBytes = Math.Max(4, Math.Min(maxReadKb, 4096)) * 1024;
            _log = log;
            _all = BuildDefinitions();
        }

        private static Func<FolderPolicy> PolicyOf(FolderPolicy policy)
        {
            if (policy == null)
                throw new ArgumentNullException(nameof(policy));
            return () => policy;
        }

        public event EventHandler ToolsChanged
        {
            add => _mode.Changed += value;
            remove => _mode.Changed -= value;
        }

        public IReadOnlyList<McpToolDefinition> AllTools => _all;

        public IReadOnlyList<McpToolDefinition> ListTools()
        {
            var policy = _policy();
            if (policy == null || !policy.IsUsable)
                return new McpToolDefinition[0];
            // Without a write grant the write tools are still offered when the user can be asked: the card can give the right for one folder.
            var canWrite = _mode.Mode == WriteMode.ReadWrite && (policy.CanAsk || policy.Grants.Any(g => g.Write));
            return _all.Where(t => t.ReadOnly || canWrite).ToList();
        }

        public string Describe(string toolName, JObject arguments)
        {
            var path = (string)arguments?["path"];
            switch (toolName)
            {
                case "fs_list": return Loc.F("Files: list {0}", path);
                case "fs_read": return Loc.F("Files: read {0}", path);
                case "fs_search": return Loc.F("Files: search “{0}” in {1}", (string)arguments?["pattern"], path);
                case "fs_write": return Loc.F("Files: write {0}", path);
                case "fs_edit": return Loc.F("Files: edit {0}", path);
                default: return null;
            }
        }

        public async Task<McpToolResult> CallAsync(string name, JObject arguments, CancellationToken cancellation)
        {
            var definition = _all.FirstOrDefault(t => t.Name == name);
            if (definition == null)
                return McpToolResult.Error("Unknown tool: " + name);
            if (!definition.ReadOnly && _mode.Mode == WriteMode.ReadOnly)
            {
                _log?.Invoke("write-refused", new { tool = name, reason = "read-only" });
                return McpToolResult.Error(WriteModeSwitch.ReadOnlyRefusal);
            }

            var args = arguments ?? new JObject();
            try
            {
                var policy = _policy() ?? throw new ToolFailure("Computer file access is turned off in the chat settings (Access → Files). The user can turn it on there.");
                switch (name)
                {
                    case "fs_list":
                        await policy.AuthorizeAsync(Optional(args, "path") ?? ".", false, cancellation, pathIsFolder: true).ConfigureAwait(false);
                        return McpToolResult.Ok(List(policy, args));
                    case "fs_read":
                        await policy.AuthorizeAsync(Required(args, "path"), false, cancellation).ConfigureAwait(false);
                        return await ReadAsync(policy, args, cancellation).ConfigureAwait(false);
                    case "fs_search":
                        await policy.AuthorizeAsync(Optional(args, "path") ?? ".", false, cancellation, pathIsFolder: true).ConfigureAwait(false);
                        return McpToolResult.Ok(await Task.Run(() => Search(policy, args, cancellation), cancellation).ConfigureAwait(false));
                    case "fs_write":
                        await policy.AuthorizeAsync(Required(args, "path"), true, cancellation).ConfigureAwait(false);
                        return await WriteAsync(policy, args, cancellation).ConfigureAwait(false);
                    case "fs_edit":
                        await policy.AuthorizeAsync(Required(args, "path"), true, cancellation).ConfigureAwait(false);
                        return await EditAsync(policy, args, cancellation).ConfigureAwait(false);
                    default: return McpToolResult.Error("Unknown tool: " + name);
                }
            }
            catch (ToolFailure ex)
            {
                return ex.Declined ? McpToolResult.Refused(ex.Message) : McpToolResult.Error(ex.Message);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return McpToolResult.Error("File system error: " + ex.Message);
            }
        }

        // ---- reading ----

        private object List(FolderPolicy policy, JObject args)
        {
            var path = policy.Authorize(Optional(args, "path") ?? ".", write: false);
            var max = Int(args, "max", 100, 1, MaxListEntries);
            if (File.Exists(path))
                throw new ToolFailure("This is a file, not a folder: " + path);
            if (!Directory.Exists(path))
                throw new ToolFailure("Folder not found: " + path);

            var entries = new List<object>();
            var total = 0;
            foreach (var entry in new DirectoryInfo(path).EnumerateFileSystemInfos().OrderBy(e => !(e is DirectoryInfo)).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                    continue; // links are not shown: the agent cannot follow them anyway
                total++;
                if (entries.Count < max)
                {
                    entries.Add(entry is FileInfo file
                        ? (object)new { name = entry.Name, type = "file", size = file.Length, modified = entry.LastWriteTime.ToString("yyyy-MM-dd HH:mm") }
                        : new { name = entry.Name, type = "dir", modified = entry.LastWriteTime.ToString("yyyy-MM-dd HH:mm") });
                }
            }
            return new { path, total, shown = entries.Count, entries };
        }

        private async Task<McpToolResult> ReadAsync(FolderPolicy policy, JObject args, CancellationToken cancellation)
        {
            var path = policy.Authorize(Required(args, "path"), write: false);
            if (Directory.Exists(path))
                throw new ToolFailure("This is a folder, not a file. Use fs_list: " + path);
            if (!File.Exists(path))
                throw new ToolFailure("File not found: " + path);

            var offset = Int(args, "offset", 1, 1, int.MaxValue);
            var limit = Int(args, "limit", 2000, 1, 10000);
            var info = new FileInfo(path);

            string text;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                var buffer = new byte[(int)Math.Min(info.Length, _maxReadBytes)];
                var read = 0;
                while (read < buffer.Length)
                {
                    var n = stream.Read(buffer, read, buffer.Length - read);
                    if (n <= 0)
                        break;
                    read += n;
                }
                if (_preview?.Supports(Path.GetExtension(path)) == true)
                {
                    if (stream.Length > _maxReadBytes)
                        throw new ToolFailure("File exceeds the configured read limit. Ask the user to attach the file or selected pages in chat.");
                    if (read == 0 || read != stream.Length || read != buffer.Length)
                        throw new ToolFailure("File is empty or changed during reading.");
                    cancellation.ThrowIfCancellationRequested();
                    return await _preview.ReadAsync(Path.GetFileName(path), buffer, offset, cancellation).ConfigureAwait(false);
                }
                if (IsBinary(buffer, read))
                    throw new ToolFailure("The file is binary and cannot be read as text: " + path + " (" + info.Length + " bytes).");
                text = Decode(buffer, read);
            }

            var lines = text.Replace("\r\n", "\n").Split('\n');
            var from = Math.Min(offset, lines.Length);
            var slice = lines.Skip(from - 1).Take(limit).ToList();
            var truncatedByBytes = info.Length > _maxReadBytes;
            var numbered = string.Join("\n", slice.Select((l, i) => (from + i) + "\t" + l));
            return McpToolResult.Ok(new
            {
                path,
                sizeBytes = info.Length,
                fromLine = from,
                toLine = from + slice.Count - 1,
                totalLinesInReadPart = lines.Length,
                truncated = truncatedByBytes || from - 1 + slice.Count < lines.Length,
                note = truncatedByBytes ? "The file is larger than the read limit (" + _maxReadBytes / 1024 + " KB): the beginning was read." : null,
                text = numbered,
            });
        }

        private object Search(FolderPolicy policy, JObject args, CancellationToken cancellation)
        {
            var root = policy.Authorize(Optional(args, "path") ?? ".", write: false);
            var pattern = Required(args, "pattern");
            var glob = Optional(args, "glob");
            var max = Int(args, "max", 50, 1, MaxSearchMatches);
            var ignoreCase = Bool(args, "ignoreCase", true);
            var regexMode = Bool(args, "regex");

            Regex regex;
            try
            {
                regex = new Regex(regexMode ? pattern : Regex.Escape(pattern),
                    (ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None) | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
            }
            catch (ArgumentException ex)
            {
                throw new ToolFailure("Invalid regular expression: " + ex.Message);
            }
            var nameFilter = glob == null ? null : GlobToRegex(glob);

            if (File.Exists(root))
                return new { path = root, matches = SearchFile(root, regex, max), scannedFiles = 1 };
            if (!Directory.Exists(root))
                throw new ToolFailure("Folder not found: " + root);

            var matches = new List<object>();
            var scanned = 0;
            var truncated = false;
            foreach (var file in EnumerateFiles(policy, root))
            {
                cancellation.ThrowIfCancellationRequested();
                if (nameFilter != null && !nameFilter.IsMatch(Path.GetFileName(file)))
                    continue;
                if (++scanned > MaxSearchFiles)
                {
                    truncated = true;
                    break;
                }
                foreach (var match in SearchFile(file, regex, max - matches.Count))
                    matches.Add(match);
                if (matches.Count >= max)
                {
                    truncated = true;
                    break;
                }
            }
            return new { path = root, matches, scannedFiles = Math.Min(scanned, MaxSearchFiles), truncated };
        }

        private static List<object> SearchFile(string file, Regex regex, int max)
        {
            var result = new List<object>();
            try
            {
                var info = new FileInfo(file);
                if (info.Length > MaxSearchFileBytes || info.Length == 0)
                    return result;
                var bytes = File.ReadAllBytes(file);
                if (IsBinary(bytes, bytes.Length))
                    return result;
                var lines = Decode(bytes, bytes.Length).Replace("\r\n", "\n").Split('\n');
                for (var i = 0; i < lines.Length && result.Count < max; i++)
                {
                    try
                    {
                        if (regex.IsMatch(lines[i]))
                            result.Add(new { file, line = i + 1, text = lines[i].Length > 300 ? lines[i].Substring(0, 300) + "…" : lines[i] });
                    }
                    catch (RegexMatchTimeoutException)
                    {
                        return result;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // The file is busy or unavailable: skip it.
            }
            return result;
        }

        private IEnumerable<string> EnumerateFiles(FolderPolicy policy, string root)
        {
            var pending = new Stack<string>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                var directory = pending.Pop();
                IEnumerable<FileSystemInfo> entries;
                try
                {
                    entries = new DirectoryInfo(directory).EnumerateFileSystemInfos().ToList();
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    continue;
                }
                foreach (var entry in entries.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
                {
                    if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                        continue;
                    if (entry is DirectoryInfo)
                    {
                        if (!SkippedDirectories.Contains(entry.Name))
                            pending.Push(entry.FullName);
                    }
                    else if (PolicyAllows(policy, entry.FullName))
                    {
                        yield return entry.FullName;
                    }
                }
            }
        }

        private static readonly HashSet<string> SkippedDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".git", "node_modules", "bin", "obj", ".vs" };

        private static bool PolicyAllows(FolderPolicy policy, string path)
        {
            try
            {
                policy.Authorize(path, write: false);
                return true;
            }
            catch (ToolFailure)
            {
                return false;
            }
        }

        private static Regex GlobToRegex(string glob)
        {
            var pattern = "^" + Regex.Escape(glob).Replace("\\*", ".*").Replace("\\?", ".") + "$";
            return new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }

        // ---- writing ----

        private async Task<McpToolResult> WriteAsync(FolderPolicy policy, JObject args, CancellationToken ct)
        {
            var path = policy.Authorize(Required(args, "path"), write: true);
            var content = (string)args["content"];
            if (content == null)
                throw new ToolFailure("The argument \"content\" is not set.");
            if (Directory.Exists(path))
                throw new ToolFailure("This is a folder: " + path);

            var exists = File.Exists(path);
            var overwrite = Bool(args, "overwrite");
            if (exists && !overwrite)
                throw new ToolFailure("The file already exists: " + path + ". To replace it entirely pass overwrite=true; for a small change use fs_edit.");
            var parent = Path.GetDirectoryName(path);

            var lines = new List<string>
            {
                Loc.F("File: {0}", path),
                exists ? Loc.F("Overwriting an existing file ({0} bytes).", new FileInfo(path).Length) : Loc.T("New file."),
                Loc.F("New content size: {0} bytes, {1} lines.", Encoding.UTF8.GetByteCount(content), content.Split('\n').Length),
            };
            lines.AddRange(Preview(Loc.T("Beginning of the content:"), content));

            var decision = await _mode.ConfirmWriteAsync(_confirmations, new ConfirmationRequest { Title = Loc.T("Write a file to disk"), Lines = lines.ToArray() }, ConfirmTimeout, ct, _log, "fs_write").ConfigureAwait(false);
            _log?.Invoke("confirmation", new { tool = "fs_write", decision = decision.ToString() });
            var refusal = Refusal(decision);
            if (refusal != null)
                return McpToolResult.Refused(refusal);

            Directory.CreateDirectory(parent);
            File.WriteAllText(path, content, new UTF8Encoding(false));
            return McpToolResult.Ok(new { written = true, path, bytes = Encoding.UTF8.GetByteCount(content), created = !exists });
        }

        private async Task<McpToolResult> EditAsync(FolderPolicy policy, JObject args, CancellationToken ct)
        {
            var path = policy.Authorize(Required(args, "path"), write: true);
            var oldText = (string)args["old"];
            var newText = (string)args["new"];
            if (string.IsNullOrEmpty(oldText))
                throw new ToolFailure("The argument \"old\" is not set: the text to be replaced.");
            if (newText == null)
                throw new ToolFailure("The argument \"new\" is not set.");
            if (!File.Exists(path))
                throw new ToolFailure("File not found: " + path);

            var info = new FileInfo(path);
            if (info.Length > MaxSearchFileBytes * 4)
                throw new ToolFailure("The file is too large to edit through the chat.");
            var bytes = File.ReadAllBytes(path);
            if (IsBinary(bytes, bytes.Length))
                throw new ToolFailure("The file is binary.");
            var hasBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
            var original = Decode(bytes, bytes.Length);
            var crlf = original.Contains("\r\n");
            var normalized = original.Replace("\r\n", "\n");
            var search = oldText.Replace("\r\n", "\n");
            var replaceAll = Bool(args, "replaceAll");

            var count = CountOccurrences(normalized, search);
            if (count == 0)
                throw new ToolFailure("The text to replace was not found in the file. Read the file again (fs_read) and copy the fragment exactly, with spaces and line breaks.");
            if (count > 1 && !replaceAll)
                throw new ToolFailure("The fragment occurs " + count + " times. Add more surrounding text so that it is unique, or pass replaceAll=true.");

            var updated = normalized.Replace(search, newText.Replace("\r\n", "\n"));
            if (crlf)
                updated = updated.Replace("\n", "\r\n");

            var lines = new List<string> { Loc.F("File: {0}", path), Loc.F("Replacements: {0}.", replaceAll ? count : 1) };
            lines.AddRange(Preview(Loc.T("Before:"), search));
            lines.AddRange(Preview(Loc.T("After:"), newText));
            var decision = await _mode.ConfirmWriteAsync(_confirmations, new ConfirmationRequest { Title = Loc.T("Edit a file on disk"), Lines = lines.ToArray() }, ConfirmTimeout, ct, _log, "fs_edit").ConfigureAwait(false);
            _log?.Invoke("confirmation", new { tool = "fs_edit", decision = decision.ToString() });
            var refusal = Refusal(decision);
            if (refusal != null)
                return McpToolResult.Refused(refusal);

            File.WriteAllText(path, updated, new UTF8Encoding(hasBom));
            return McpToolResult.Ok(new { edited = true, path, replacements = replaceAll ? count : 1 });
        }

        private static string Refusal(ConfirmationDecision decision)
        {
            switch (decision)
            {
                case ConfirmationDecision.Approved: return null;
                case ConfirmationDecision.Rejected: return "The user declined the file change. Do not repeat it without a new request.";
                case ConfirmationDecision.TimedOut: return "The user did not answer the card in time, the change was not made.";
                default: return "The change was cancelled.";
            }
        }

        private static IEnumerable<string> Preview(string title, string text)
        {
            var lines = text.Replace("\r\n", "\n").Split('\n');
            yield return title;
            foreach (var line in lines.Take(PreviewLines))
                yield return "  " + (line.Length > 160 ? line.Substring(0, 160) + "…" : line);
            if (lines.Length > PreviewLines)
                yield return Loc.F("  … more lines: {0}", lines.Length - PreviewLines);
        }

        private static int CountOccurrences(string text, string value)
        {
            var count = 0;
            for (var index = text.IndexOf(value, StringComparison.Ordinal); index >= 0; index = text.IndexOf(value, index + value.Length, StringComparison.Ordinal))
                count++;
            return count;
        }

        // ---- encodings ----

        private static bool IsBinary(byte[] buffer, int length)
        {
            var check = Math.Min(length, 8192);
            for (var i = 0; i < check; i++)
            {
                if (buffer[i] == 0)
                    return true;
            }
            return false;
        }

        /// <summary>UTF-8 (with or without a BOM); if that fails, Windows-1251 (common for Cyrillic files), as a last resort Latin-1.</summary>
        private static string Decode(byte[] buffer, int length)
        {
            var start = length >= 3 && buffer[0] == 0xEF && buffer[1] == 0xBB && buffer[2] == 0xBF ? 3 : 0;
            try
            {
                return StrictUtf8.GetString(buffer, start, length - start);
            }
            catch (DecoderFallbackException)
            {
                // The file may have been cut in the middle of a multi-byte character by the read limit.
                for (var trim = 1; trim <= 3 && length - start - trim > 0; trim++)
                {
                    try
                    {
                        return StrictUtf8.GetString(buffer, start, length - start - trim);
                    }
                    catch (DecoderFallbackException)
                    {
                    }
                }
                try
                {
                    return Encoding.GetEncoding(1251).GetString(buffer, start, length - start);
                }
                catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException)
                {
                    return Encoding.GetEncoding("iso-8859-1").GetString(buffer, start, length - start);
                }
            }
        }

        // ---- descriptions ----

        private IReadOnlyList<McpToolDefinition> BuildDefinitions() => new[]
        {
            new McpToolDefinition("fs_list", "The contents of a folder on the user's computer (allowed folders only): name, type, size.",
                Schema(new JObject { ["path"] = Str("A folder; a relative path is counted from the first allowed folder"), ["max"] = Num("How many entries to show, up to 300") }), true),
            new McpToolDefinition("fs_read", "Reads a text file with line numbers. For large files use offset and limit." + _preview?.Description,
                Schema(new JObject { ["path"] = Str("Path to the file"), ["offset"] = Num("Which line to start from, 1-based"), ["limit"] = Num("How many lines, up to 10000") }, "path"), true),
            new McpToolDefinition("fs_search", "Searches for text in the files of a folder (recursively) and shows the file, the line number and the line. Binary files and service folders (.git, bin, obj) are skipped.",
                Schema(new JObject
                {
                    ["pattern"] = Str("What to look for: plain text, or a regular expression if regex=true"),
                    ["path"] = Str("A folder or a file"),
                    ["glob"] = Str("A file name filter, for example *.cs"),
                    ["regex"] = Flag("Treat pattern as a regular expression"),
                    ["ignoreCase"] = Flag("Ignore case (yes by default)"),
                    ["max"] = Num("How many matches to show, up to 100"),
                }, "pattern"), true),
            new McpToolDefinition("fs_write", "Creates a file or replaces it entirely (overwrite=true). The user confirms the write with a card. For small changes use fs_edit.",
                Schema(new JObject { ["path"] = Str("Path to the file"), ["content"] = Str("The new content"), ["overwrite"] = Flag("Allow replacing an existing file") }, "path", "content"), false),
            new McpToolDefinition("fs_edit", "Replaces a fragment of text in a file. The fragment old must occur exactly once (or replaceAll=true). The user confirms the edit with a card.",
                Schema(new JObject { ["path"] = Str("Path to the file"), ["old"] = Str("The exact text to replace"), ["new"] = Str("The new text"), ["replaceAll"] = Flag("Replace all occurrences") }, "path", "old", "new"), false),
        };
    }
}
