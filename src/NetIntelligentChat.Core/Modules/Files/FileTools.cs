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
    /// <summary>
    /// Файловые инструменты агента: список, чтение, поиск, запись и правка текстовых файлов в разрешённых папках.
    /// Запись идёт только в режиме «Запись с подтверждением», в папках с правом записи и после карточки с описанием изменения.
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

        private readonly FolderPolicy _policy;
        private readonly WriteModeSwitch _mode;
        private readonly IConfirmationService _confirmations;
        private readonly int _maxReadBytes;
        private readonly Action<string, object> _log;
        private readonly IReadOnlyList<McpToolDefinition> _all;

        public FileTools(FolderPolicy policy, WriteModeSwitch mode, IConfirmationService confirmations, int maxReadKb = 256, Action<string, object> log = null)
        {
            _policy = policy ?? throw new ArgumentNullException(nameof(policy));
            _mode = mode ?? throw new ArgumentNullException(nameof(mode));
            _confirmations = confirmations ?? throw new ArgumentNullException(nameof(confirmations));
            _maxReadBytes = Math.Max(4, Math.Min(maxReadKb, 4096)) * 1024;
            _log = log;
            _all = BuildDefinitions();
            _mode.Changed += (s, e) => ToolsChanged?.Invoke(this, EventArgs.Empty);
        }

        public event EventHandler ToolsChanged;

        public IReadOnlyList<McpToolDefinition> AllTools => _all;

        public IReadOnlyList<McpToolDefinition> ListTools()
        {
            if (!_policy.HasFolders)
                return new McpToolDefinition[0];
            var canWrite = _mode.Mode == WriteMode.ReadWrite && _policy.Grants.Any(g => g.Write);
            return _all.Where(t => t.ReadOnly || canWrite).ToList();
        }

        public string Describe(string toolName, JObject arguments)
        {
            var path = (string)arguments?["path"];
            switch (toolName)
            {
                case "fs_list": return Loc.F("Файлы: список {0}", path);
                case "fs_read": return Loc.F("Файлы: чтение {0}", path);
                case "fs_search": return Loc.F("Файлы: поиск «{0}» в {1}", (string)arguments?["pattern"], path);
                case "fs_write": return Loc.F("Файлы: запись {0}", path);
                case "fs_edit": return Loc.F("Файлы: правка {0}", path);
                default: return null;
            }
        }

        public async Task<McpToolResult> CallAsync(string name, JObject arguments, CancellationToken cancellation)
        {
            var definition = _all.FirstOrDefault(t => t.Name == name);
            if (definition == null)
                return McpToolResult.Error("Неизвестный инструмент: " + name);
            if (!definition.ReadOnly && _mode.Mode == WriteMode.ReadOnly)
            {
                _log?.Invoke("write-refused", new { tool = name, reason = "read-only" });
                return McpToolResult.Error(WriteModeSwitch.ReadOnlyRefusal);
            }

            var args = arguments ?? new JObject();
            try
            {
                switch (name)
                {
                    case "fs_list": return McpToolResult.Ok(List(args));
                    case "fs_read": return McpToolResult.Ok(Read(args));
                    case "fs_search": return McpToolResult.Ok(await Task.Run(() => Search(args, cancellation), cancellation).ConfigureAwait(false));
                    case "fs_write": return await WriteAsync(args, cancellation).ConfigureAwait(false);
                    case "fs_edit": return await EditAsync(args, cancellation).ConfigureAwait(false);
                    default: return McpToolResult.Error("Неизвестный инструмент: " + name);
                }
            }
            catch (ToolFailure ex)
            {
                return ex.Declined ? McpToolResult.Refused(ex.Message) : McpToolResult.Error(ex.Message);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                return McpToolResult.Error("Ошибка файловой системы: " + ex.Message);
            }
        }

        // ---- чтение ----

        private object List(JObject args)
        {
            var path = _policy.Authorize(Optional(args, "path") ?? ".", write: false);
            var max = Int(args, "max", 100, 1, MaxListEntries);
            if (File.Exists(path))
                throw new ToolFailure("Это файл, а не папка: " + path);
            if (!Directory.Exists(path))
                throw new ToolFailure("Папка не найдена: " + path);

            var entries = new List<object>();
            var total = 0;
            foreach (var entry in new DirectoryInfo(path).EnumerateFileSystemInfos().OrderBy(e => !(e is DirectoryInfo)).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                    continue; // ссылки не показываем: по ним агент всё равно не пройдёт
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

        private object Read(JObject args)
        {
            var path = _policy.Authorize(Required(args, "path"), write: false);
            if (Directory.Exists(path))
                throw new ToolFailure("Это папка, а не файл. Используй fs_list: " + path);
            if (!File.Exists(path))
                throw new ToolFailure("Файл не найден: " + path);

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
                if (IsBinary(buffer, read))
                    throw new ToolFailure("Файл бинарный, прочитать его как текст нельзя: " + path + " (" + info.Length + " байт).");
                text = Decode(buffer, read);
            }

            var lines = text.Replace("\r\n", "\n").Split('\n');
            var from = Math.Min(offset, lines.Length);
            var slice = lines.Skip(from - 1).Take(limit).ToList();
            var truncatedByBytes = info.Length > _maxReadBytes;
            var numbered = string.Join("\n", slice.Select((l, i) => (from + i) + "\t" + l));
            return new
            {
                path,
                sizeBytes = info.Length,
                fromLine = from,
                toLine = from + slice.Count - 1,
                totalLinesInReadPart = lines.Length,
                truncated = truncatedByBytes || from - 1 + slice.Count < lines.Length,
                note = truncatedByBytes ? "Файл больше лимита чтения (" + _maxReadBytes / 1024 + " КБ): прочитано начало." : null,
                text = numbered,
            };
        }

        private object Search(JObject args, CancellationToken cancellation)
        {
            var root = _policy.Authorize(Optional(args, "path") ?? ".", write: false);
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
                throw new ToolFailure("Некорректное регулярное выражение: " + ex.Message);
            }
            var nameFilter = glob == null ? null : GlobToRegex(glob);

            if (File.Exists(root))
                return new { path = root, matches = SearchFile(root, regex, max), scannedFiles = 1 };
            if (!Directory.Exists(root))
                throw new ToolFailure("Папка не найдена: " + root);

            var matches = new List<object>();
            var scanned = 0;
            var truncated = false;
            foreach (var file in EnumerateFiles(root))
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
                // Файл занят или недоступен: пропускаем.
            }
            return result;
        }

        private IEnumerable<string> EnumerateFiles(string root)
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
                    else if (PolicyAllows(entry.FullName))
                    {
                        yield return entry.FullName;
                    }
                }
            }
        }

        private static readonly HashSet<string> SkippedDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".git", "node_modules", "bin", "obj", ".vs" };

        private bool PolicyAllows(string path)
        {
            try
            {
                _policy.Authorize(path, write: false);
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

        // ---- запись ----

        private async Task<McpToolResult> WriteAsync(JObject args, CancellationToken ct)
        {
            var path = _policy.Authorize(Required(args, "path"), write: true);
            var content = (string)args["content"];
            if (content == null)
                throw new ToolFailure("Не указан аргумент «content».");
            if (Directory.Exists(path))
                throw new ToolFailure("Это папка: " + path);

            var exists = File.Exists(path);
            var overwrite = Bool(args, "overwrite");
            if (exists && !overwrite)
                throw new ToolFailure("Файл уже существует: " + path + ". Чтобы заменить его целиком, передай overwrite=true; для небольшой правки используй fs_edit.");
            var parent = Path.GetDirectoryName(path);

            var lines = new List<string>
            {
                Loc.F("Файл: {0}", path),
                exists ? Loc.F("Перезапись существующего файла ({0} байт).", new FileInfo(path).Length) : Loc.T("Новый файл."),
                Loc.F("Размер нового содержимого: {0} байт, строк: {1}.", Encoding.UTF8.GetByteCount(content), content.Split('\n').Length),
            };
            lines.AddRange(Preview(Loc.T("Начало содержимого:"), content));

            var decision = await _mode.ConfirmWriteAsync(_confirmations, new ConfirmationRequest { Title = Loc.T("Записать файл на диск"), Lines = lines.ToArray() }, ConfirmTimeout, ct, _log, "fs_write").ConfigureAwait(false);
            _log?.Invoke("confirmation", new { tool = "fs_write", decision = decision.ToString() });
            var refusal = Refusal(decision);
            if (refusal != null)
                return McpToolResult.Refused(refusal);

            Directory.CreateDirectory(parent);
            File.WriteAllText(path, content, new UTF8Encoding(false));
            return McpToolResult.Ok(new { written = true, path, bytes = Encoding.UTF8.GetByteCount(content), created = !exists });
        }

        private async Task<McpToolResult> EditAsync(JObject args, CancellationToken ct)
        {
            var path = _policy.Authorize(Required(args, "path"), write: true);
            var oldText = (string)args["old"];
            var newText = (string)args["new"];
            if (string.IsNullOrEmpty(oldText))
                throw new ToolFailure("Не указан аргумент «old»: текст, который нужно заменить.");
            if (newText == null)
                throw new ToolFailure("Не указан аргумент «new».");
            if (!File.Exists(path))
                throw new ToolFailure("Файл не найден: " + path);

            var info = new FileInfo(path);
            if (info.Length > MaxSearchFileBytes * 4)
                throw new ToolFailure("Файл слишком большой для правки через чат.");
            var bytes = File.ReadAllBytes(path);
            if (IsBinary(bytes, bytes.Length))
                throw new ToolFailure("Файл бинарный.");
            var hasBom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
            var original = Decode(bytes, bytes.Length);
            var crlf = original.Contains("\r\n");
            var normalized = original.Replace("\r\n", "\n");
            var search = oldText.Replace("\r\n", "\n");
            var replaceAll = Bool(args, "replaceAll");

            var count = CountOccurrences(normalized, search);
            if (count == 0)
                throw new ToolFailure("Текст для замены не найден в файле. Прочитай файл заново (fs_read) и скопируй фрагмент точно, с пробелами и переносами.");
            if (count > 1 && !replaceAll)
                throw new ToolFailure("Фрагмент встречается " + count + " раз. Добавь больше окружающего текста, чтобы он был единственным, или передай replaceAll=true.");

            var updated = normalized.Replace(search, newText.Replace("\r\n", "\n"));
            if (crlf)
                updated = updated.Replace("\n", "\r\n");

            var lines = new List<string> { Loc.F("Файл: {0}", path), Loc.F("Замен: {0}.", replaceAll ? count : 1) };
            lines.AddRange(Preview(Loc.T("Было:"), search));
            lines.AddRange(Preview(Loc.T("Станет:"), newText));
            var decision = await _mode.ConfirmWriteAsync(_confirmations, new ConfirmationRequest { Title = Loc.T("Изменить файл на диске"), Lines = lines.ToArray() }, ConfirmTimeout, ct, _log, "fs_edit").ConfigureAwait(false);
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
                case ConfirmationDecision.Rejected: return "Пользователь отклонил изменение файла. Не повторяй его без новой просьбы.";
                case ConfirmationDecision.TimedOut: return "Пользователь не ответил на карточку вовремя, изменение не выполнено.";
                default: return "Изменение отменено.";
            }
        }

        private static IEnumerable<string> Preview(string title, string text)
        {
            var lines = text.Replace("\r\n", "\n").Split('\n');
            yield return title;
            foreach (var line in lines.Take(PreviewLines))
                yield return "  " + (line.Length > 160 ? line.Substring(0, 160) + "…" : line);
            if (lines.Length > PreviewLines)
                yield return Loc.F("  … ещё строк: {0}", lines.Length - PreviewLines);
        }

        private static int CountOccurrences(string text, string value)
        {
            var count = 0;
            for (var index = text.IndexOf(value, StringComparison.Ordinal); index >= 0; index = text.IndexOf(value, index + value.Length, StringComparison.Ordinal))
                count++;
            return count;
        }

        // ---- кодировки ----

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

        /// <summary>UTF-8 (с BOM или без); если не получилось, Windows-1251 (типичный для русских файлов), в крайнем случае Latin-1.</summary>
        private static string Decode(byte[] buffer, int length)
        {
            var start = length >= 3 && buffer[0] == 0xEF && buffer[1] == 0xBB && buffer[2] == 0xBF ? 3 : 0;
            try
            {
                return StrictUtf8.GetString(buffer, start, length - start);
            }
            catch (DecoderFallbackException)
            {
                // Файл мог оборваться на середине многобайтового символа из-за лимита чтения.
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

        // ---- описания ----

        private static IReadOnlyList<McpToolDefinition> BuildDefinitions() => new[]
        {
            new McpToolDefinition("fs_list", "Содержимое папки на компьютере пользователя (только разрешённые папки): имя, тип, размер.",
                Schema(new JObject { ["path"] = Str("Папка; относительный путь считается от первой разрешённой папки"), ["max"] = Num("Сколько записей показать, до 300") }), true),
            new McpToolDefinition("fs_read", "Читает текстовый файл с номерами строк. Для больших файлов используй offset и limit.",
                Schema(new JObject { ["path"] = Str("Путь к файлу"), ["offset"] = Num("С какой строки читать, с 1"), ["limit"] = Num("Сколько строк, до 10000") }, "path"), true),
            new McpToolDefinition("fs_search", "Ищет текст в файлах папки (рекурсивно) и показывает файл, номер строки и строку. Бинарные файлы и служебные папки (.git, bin, obj) пропускаются.",
                Schema(new JObject
                {
                    ["pattern"] = Str("Что искать: обычный текст или регулярное выражение, если regex=true"),
                    ["path"] = Str("Папка или файл"),
                    ["glob"] = Str("Фильтр по имени файла, например *.cs"),
                    ["regex"] = Flag("Считать pattern регулярным выражением"),
                    ["ignoreCase"] = Flag("Не различать регистр (по умолчанию да)"),
                    ["max"] = Num("Сколько совпадений показать, до 100"),
                }, "pattern"), true),
            new McpToolDefinition("fs_write", "Создаёт файл или целиком заменяет его (overwrite=true). Пользователь подтверждает запись карточкой. Для небольших правок используй fs_edit.",
                Schema(new JObject { ["path"] = Str("Путь к файлу"), ["content"] = Str("Новое содержимое"), ["overwrite"] = Flag("Разрешить замену существующего файла") }, "path", "content"), false),
            new McpToolDefinition("fs_edit", "Заменяет фрагмент текста в файле. Фрагмент old должен встречаться ровно один раз (или replaceAll=true). Пользователь подтверждает правку карточкой.",
                Schema(new JObject { ["path"] = Str("Путь к файлу"), ["old"] = Str("Точный текст, который нужно заменить"), ["new"] = Str("Новый текст"), ["replaceAll"] = Flag("Заменить все вхождения") }, "path", "old", "new"), false),
        };
    }
}
