using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using NetIntelligentChat.Core.Chat;

namespace NetIntelligentChat.Wpf.Hosting
{
    /// <summary>
    /// Журнал модуля: одна JSON-строка на событие в %LocalAppData%\PilotIntelligentChat\logs. Текстов бесед и ответов модели
    /// в нём нет, только события (запуск движка, вызов инструмента, решение по карточке, ошибки). Значения ключей вычищаются.
    /// Файлы старше 14 дней удаляются при старте, размер файла за день ограничен.
    /// </summary>
    internal sealed class FileLog
    {
        private const long DailyLimitBytes = 8 * 1024 * 1024;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        private readonly string _directory;
        private readonly SecretRedactor _redactor;
        private readonly object _gate = new object();

        public FileLog(string directory, SecretRedactor redactor)
        {
            _directory = directory;
            _redactor = redactor;
            try
            {
                Directory.CreateDirectory(directory);
                foreach (var old in Directory.GetFiles(directory, "chat-*.log").Where(f => File.GetLastWriteTime(f) < DateTime.Now.AddDays(-14)))
                    File.Delete(old);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // Журнал не критичен: работаем без него.
            }
        }

        public string Directory_ => _directory;

        public void Write(string kind, object data)
        {
            try
            {
                var line = JsonConvert.SerializeObject(new { t = DateTime.Now.ToString("HH:mm:ss.fff"), kind, data });
                line = _redactor.Redact(line);
                var path = Path.Combine(_directory, "chat-" + DateTime.Now.ToString("yyyyMMdd") + ".log");
                lock (_gate)
                {
                    if (File.Exists(path) && new FileInfo(path).Length > DailyLimitBytes)
                        return;
                    using (var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
                    {
                        var bytes = Utf8.GetBytes(line + Environment.NewLine);
                        stream.Write(bytes, 0, bytes.Length);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is JsonException)
            {
                // Журнал не должен ронять клиент, но и пропадать молча ему нельзя: оставляем след о сбое рядом.
                NoteFailure(ex);
            }
        }

        private void NoteFailure(Exception ex)
        {
            try
            {
                lock (_gate)
                    File.AppendAllText(Path.Combine(_directory, "log-failures.txt"), DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + ex.GetType().Name + ": " + ex.Message + Environment.NewLine, Utf8);
            }
            catch (Exception inner) when (inner is IOException || inner is UnauthorizedAccessException)
            {
                // Если не пишется и это, больше сделать нечего.
            }
        }
    }
}
