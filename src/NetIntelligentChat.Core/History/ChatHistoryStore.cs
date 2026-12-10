using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using NetIntelligentChat.Core.Settings;

namespace NetIntelligentChat.Core.History
{
    /// <summary>Хранилище истории чатов. Бывает пустым (<see cref="NullChatHistory"/>), когда история отключена.</summary>
    public interface IChatHistory
    {
        IReadOnlyList<ChatSummary> List();
        ChatRecord Load(string id);
        void Save(ChatRecord record);
        void Delete(string id);
        void Rename(string id, string title);
        void Clear();
    }

    /// <summary>История выключена в настройках: ничего не сохраняется.</summary>
    public sealed class NullChatHistory : IChatHistory
    {
        public IReadOnlyList<ChatSummary> List() => new ChatSummary[0];
        public ChatRecord Load(string id) => null;
        public void Save(ChatRecord record) { }
        public void Delete(string id) { }
        public void Rename(string id, string title) { }
        public void Clear() { }
    }

    /// <summary>
    /// История чатов в профиле пользователя: по файлу на чат плюс индекс для списка. Содержимое шифруется тем же защитником, что и ключи (DPAPI):
    /// в чатах лежат данные Pilot, которые агент прочитал. Запись атомарная. Битый файл пропускается, а не роняет список.
    /// </summary>
    public sealed class ChatHistoryStore : IChatHistory
    {
        private const string Prefix = "chat1:";
        private const string IndexFile = "index.chats";
        private static readonly Regex ValidId = new Regex("^[0-9a-f]{32}$", RegexOptions.Compiled);
        private static readonly Encoding Utf8 = new UTF8Encoding(false);

        private readonly string _directory;
        private readonly ISecretProtector _protector;
        private readonly int _maxChats;
        private readonly Action<string, object> _log;
        private readonly object _gate = new object();
        private List<ChatSummary> _index;

        public ChatHistoryStore(string directory, ISecretProtector protector, int maxChats = 200, Action<string, object> log = null)
        {
            _directory = directory ?? throw new ArgumentNullException(nameof(directory));
            _protector = protector ?? throw new ArgumentNullException(nameof(protector));
            _maxChats = Math.Max(1, maxChats);
            _log = log;
        }

        public string Directory => _directory;

        public IReadOnlyList<ChatSummary> List()
        {
            lock (_gate)
                return Index().OrderByDescending(s => s.UpdatedUtc).ToList();
        }

        public ChatRecord Load(string id)
        {
            if (!IsValidId(id))
                return null;
            lock (_gate)
            {
                var path = PathOf(id);
                if (!File.Exists(path))
                    return null;
                try
                {
                    var record = JsonConvert.DeserializeObject<ChatRecord>(Read(path));
                    if (record == null || record.Id != id)
                        return null;
                    record.Items = record.Items ?? new List<TranscriptItem>();
                    return record;
                }
                catch (Exception ex) when (ex is JsonException || ex is IOException || ex is FormatException || ex is System.Security.Cryptography.CryptographicException)
                {
                    _log?.Invoke("history-load-failed", new { id, ex.Message });
                    return null;
                }
            }
        }

        public void Save(ChatRecord record)
        {
            if (record == null || !IsValidId(record.Id))
                return;
            lock (_gate)
            {
                System.IO.Directory.CreateDirectory(_directory);
                record.UpdatedUtc = DateTime.UtcNow;
                if (string.IsNullOrWhiteSpace(record.Title))
                    record.Title = ChatRecord.TitleFrom(record.Items.FirstOrDefault(i => i.Kind == TranscriptKind.User)?.Text);
                Write(PathOf(record.Id), JsonConvert.SerializeObject(record));

                var index = Index();
                index.RemoveAll(s => s.Id == record.Id);
                index.Add(Summarize(record));
                Prune(index);
                WriteIndex(index);
            }
        }

        public void Delete(string id)
        {
            if (!IsValidId(id))
                return;
            lock (_gate)
            {
                TryDelete(PathOf(id));
                var index = Index();
                if (index.RemoveAll(s => s.Id == id) > 0)
                    WriteIndex(index);
            }
        }

        public void Rename(string id, string title)
        {
            var record = Load(id);
            if (record == null || string.IsNullOrWhiteSpace(title))
                return;
            var updated = record.UpdatedUtc;
            record.Title = title.Trim().Length <= 120 ? title.Trim() : title.Trim().Substring(0, 120);
            Save(record);
            lock (_gate)
            {
                // Переименование не должно поднимать чат вверх списка.
                var summary = Index().FirstOrDefault(s => s.Id == id);
                if (summary != null)
                {
                    summary.UpdatedUtc = updated;
                    WriteIndex(Index());
                }
            }
        }

        public void Clear()
        {
            lock (_gate)
            {
                if (System.IO.Directory.Exists(_directory))
                {
                    foreach (var file in System.IO.Directory.GetFiles(_directory, "chat-*.chat"))
                        TryDelete(file);
                    TryDelete(System.IO.Path.Combine(_directory, IndexFile));
                }
                _index = new List<ChatSummary>();
            }
        }

        // ---- индекс ----

        private List<ChatSummary> Index()
        {
            if (_index != null)
                return _index;
            try
            {
                var path = System.IO.Path.Combine(_directory, IndexFile);
                if (File.Exists(path))
                {
                    _index = JsonConvert.DeserializeObject<List<ChatSummary>>(Read(path)) ?? new List<ChatSummary>();
                    // Индекс мог отстать от файлов (сбой между записью чата и индекса): ловим пропавшие и лишние.
                    if (IndexMatchesFiles(_index))
                        return _index;
                }
            }
            catch (Exception ex) when (ex is JsonException || ex is IOException || ex is FormatException || ex is System.Security.Cryptography.CryptographicException)
            {
                _log?.Invoke("history-index-broken", ex.Message);
            }
            _index = Rebuild();
            return _index;
        }

        private bool IndexMatchesFiles(List<ChatSummary> index)
        {
            var files = System.IO.Directory.Exists(_directory)
                ? System.IO.Directory.GetFiles(_directory, "chat-*.chat").Select(f => System.IO.Path.GetFileNameWithoutExtension(f).Substring("chat-".Length)).ToList()
                : new List<string>();
            return files.Count == index.Count && files.All(f => index.Any(s => s.Id == f));
        }

        private List<ChatSummary> Rebuild()
        {
            var result = new List<ChatSummary>();
            if (System.IO.Directory.Exists(_directory))
            {
                foreach (var file in System.IO.Directory.GetFiles(_directory, "chat-*.chat"))
                {
                    var id = System.IO.Path.GetFileNameWithoutExtension(file).Substring("chat-".Length);
                    var record = Load(id);
                    if (record != null)
                        result.Add(Summarize(record));
                }
            }
            if (System.IO.Directory.Exists(_directory))
                WriteIndex(result);
            return result;
        }

        private void Prune(List<ChatSummary> index)
        {
            if (index.Count <= _maxChats)
                return;
            foreach (var old in index.OrderBy(s => s.UpdatedUtc).Take(index.Count - _maxChats).ToList())
            {
                TryDelete(PathOf(old.Id));
                index.Remove(old);
            }
        }

        private void WriteIndex(List<ChatSummary> index)
        {
            _index = index;
            Write(System.IO.Path.Combine(_directory, IndexFile), JsonConvert.SerializeObject(index));
        }

        private static ChatSummary Summarize(ChatRecord record) => new ChatSummary
        {
            Id = record.Id,
            Title = record.Title,
            UpdatedUtc = record.UpdatedUtc,
            Model = record.Model,
            EngineId = record.EngineId,
            Messages = record.Items.Count(i => i.Kind == TranscriptKind.User),
        };

        // ---- файлы ----

        private string PathOf(string id) => System.IO.Path.Combine(_directory, "chat-" + id + ".chat");

        public static bool IsValidId(string id) => id != null && ValidId.IsMatch(id);

        private string Read(string path)
        {
            var text = File.ReadAllText(path, Utf8);
            if (!text.StartsWith(Prefix, StringComparison.Ordinal))
                throw new FormatException("Неизвестный формат файла истории.");
            return _protector.Unprotect(text.Substring(Prefix.Length));
        }

        /// <summary>
        /// Атомарная запись: во временный файл, затем замена. Замена файла в профиле иногда не удаётся из-за антивируса или индексатора
        /// («Не удаётся удалить заменяемый файл»): пробуем несколько раз, в крайнем случае перезаписываем файл напрямую.
        /// </summary>
        private void Write(string path, string json)
        {
            var temp = path + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
            File.WriteAllText(temp, Prefix + _protector.Protect(json), Utf8);
            try
            {
                for (var attempt = 1; ; attempt++)
                {
                    try
                    {
                        if (File.Exists(path))
                            File.Replace(temp, path, null);
                        else
                            File.Move(temp, path);
                        return;
                    }
                    catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException) && attempt < 4)
                    {
                        System.Threading.Thread.Sleep(50 * attempt);
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                    {
                        _log?.Invoke("history-replace-fallback", new { ex.Message });
                        File.Copy(temp, path, true);
                        return;
                    }
                }
            }
            finally
            {
                TryDelete(temp);
            }
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch (IOException)
            {
                // Файл занят: удалится при следующей очистке.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
