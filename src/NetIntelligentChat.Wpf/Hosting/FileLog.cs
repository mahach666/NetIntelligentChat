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
    /// The module's log: one JSON line per event in %LocalAppData%\<ProductId>\logs. There are no texts of conversations or model answers
    /// in it, only events (an engine start, a tool call, a decision on a card, errors). Key values are scrubbed.
    /// Files older than 14 days are deleted at start, the size of a day's file is limited.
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
                // The log is not critical: work without it.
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
                // The log must not crash the host, but it must not disappear silently either: leave a trace of the failure next to it.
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
                // If even that cannot be written, there is nothing more to do.
            }
        }
    }
}
