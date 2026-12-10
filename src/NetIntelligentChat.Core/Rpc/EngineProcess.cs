using NetIntelligentChat.Core.Rpc;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace NetIntelligentChat.Core.Rpc
{
    /// <summary>Как запускать движок: исполняемый файл, аргументы, окружение.</summary>
    public sealed class EngineLaunch
    {
        public string DisplayName { get; set; }
        public string FileName { get; set; }
        public string[] Arguments { get; set; } = new string[0];
        public string WorkingDirectory { get; set; }

        /// <summary>Переменные окружения поверх унаследованных. Значение null удаляет переменную из окружения движка.</summary>
        public IDictionary<string, string> Environment { get; set; } = new Dictionary<string, string>();

        /// <summary>Значения, которые нельзя писать в журнал (ключи провайдеров).</summary>
        public IList<string> SecretValues { get; set; } = new List<string>();

        /// <summary>true: модель выбрана конфигурацией или окружением, session/set_model не нужен.</summary>
        public bool ModelAppliedByConfig { get; set; }

        /// <summary>
        /// true: запуск настроен нами (инструменты оболочки и правки файлов запрещены конфигурацией), поэтому запросы разрешений
        /// движка можно отвечать автоматически: подтверждение записи даёт карточка в клиенте. Для чужих движков false.
        /// </summary>
        public bool RestrictedByUs { get; set; }

        /// <summary>true: системный промпт Pilot доставляется конфигурацией движка. Иначе его добавляют к первому запросу.</summary>
        public bool SystemPromptDelivered { get; set; }
    }

    /// <summary>Дочерний процесс движка с перенаправленными потоками. Завершается вместе с чатом вместе со своими потомками.</summary>
    public sealed class EngineProcess : IDisposable
    {
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
        private const int StderrLines = 60;

        private readonly Process _process;
        private readonly object _gate = new object();
        private readonly Queue<string> _stderr = new Queue<string>();
        private int _disposed;

        private EngineProcess(Process process)
        {
            _process = process;
        }

        private StreamWriter _input;

        public TextReader Output => _process.StandardOutput;
        public TextWriter Input => _input;
        public int Id => _process.Id;
        public bool HasExited => _process.HasExited;

        /// <summary>Движок завершился сам или был остановлен.</summary>
        public event EventHandler Exited;

        public static EngineProcess Start(EngineLaunch launch)
        {
            var fileName = launch.FileName;
            var arguments = ArgumentQuoting.Join(launch.Arguments ?? new string[0]);

            // npm ставит .cmd-обёртки, их запускает только командный процессор.
            var extension = Path.GetExtension(fileName)?.ToLowerInvariant();
            if (extension == ".cmd" || extension == ".bat")
            {
                arguments = "/d /s /c \"" + ArgumentQuoting.Join(new[] { fileName }.Concat(launch.Arguments ?? new string[0])) + "\"";
                fileName = System.Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
            }

            var info = new ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                WorkingDirectory = string.IsNullOrEmpty(launch.WorkingDirectory) ? Directory.GetCurrentDirectory() : launch.WorkingDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Utf8,
                StandardErrorEncoding = Utf8,
            };
            foreach (var pair in launch.Environment ?? new Dictionary<string, string>())
            {
                if (pair.Value == null)
                    info.EnvironmentVariables.Remove(pair.Key);
                else
                    info.EnvironmentVariables[pair.Key] = pair.Value;
            }

            var process = new Process { StartInfo = info, EnableRaisingEvents = true };
            var engine = new EngineProcess(process);
            process.ErrorDataReceived += (s, e) => engine.OnStderr(e.Data);
            process.Exited += (s, e) => engine.Exited?.Invoke(engine, EventArgs.Empty);
            process.Start();
            process.BeginErrorReadLine();
            // Поток stdin без BOM: протокол построчный, лишние байты в начале ломают разбор у некоторых движков.
            engine._input = new StreamWriter(process.StandardInput.BaseStream, Utf8) { AutoFlush = true, NewLine = "\n" };
            return engine;
        }

        /// <summary>Последние строки stderr: причина падения для пользователя и журнала.</summary>
        public string RecentStderr()
        {
            lock (_gate)
                return string.Join("\n", _stderr);
        }

        public event Action<string> StderrLine;

        private void OnStderr(string line)
        {
            if (line == null)
                return;
            lock (_gate)
            {
                _stderr.Enqueue(line);
                while (_stderr.Count > StderrLines)
                    _stderr.Dequeue();
            }
            StderrLine?.Invoke(line);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 1)
                return;
            try
            {
                if (!_process.HasExited)
                    KillTree(_process);
            }
            catch (InvalidOperationException)
            {
                // Процесс уже завершён.
            }
            try
            {
                _process.Dispose();
            }
            catch (InvalidOperationException)
            {
            }
        }

        private static void KillTree(Process process)
        {
            if (System.Environment.OSVersion.Platform == PlatformID.Win32NT)
            {
                // OpenCode запускает вспомогательный процесс: убиваем всё дерево, иначе он останется висеть.
                try
                {
                    var kill = Process.Start(new ProcessStartInfo
                    {
                        FileName = "taskkill",
                        Arguments = "/PID " + process.Id + " /T /F",
                        UseShellExecute = false,
                        CreateNoWindow = true,
                    });
                    kill?.WaitForExit(5000);
                    return;
                }
                catch (System.ComponentModel.Win32Exception)
                {
                    // Нет taskkill: падаем на обычное завершение.
                }
            }
            process.Kill();
        }
    }

    /// <summary>Склейка аргументов командной строки по правилам Windows (CommandLineToArgvW).</summary>
    public static class ArgumentQuoting
    {
        public static string Join(IEnumerable<string> arguments) => string.Join(" ", arguments.Select(Quote));

        /// <summary>Разбор строки аргументов, которую пользователь ввёл в настройках: пробелы разделяют, двойные кавычки группируют.</summary>
        public static string[] Split(string commandLine)
        {
            var result = new List<string>();
            if (string.IsNullOrWhiteSpace(commandLine))
                return result.ToArray();

            var current = new StringBuilder();
            var inQuotes = false;
            var hasToken = false;
            for (var i = 0; i < commandLine.Length; i++)
            {
                var c = commandLine[i];
                if (c == '\\')
                {
                    var count = 0;
                    while (i < commandLine.Length && commandLine[i] == '\\')
                    {
                        count++;
                        i++;
                    }
                    if (i < commandLine.Length && commandLine[i] == '"')
                    {
                        current.Append('\\', count / 2);
                        if (count % 2 == 1)
                            current.Append('"');
                        else
                            inQuotes = !inQuotes;
                    }
                    else
                    {
                        current.Append('\\', count);
                        i--;
                    }
                    hasToken = true;
                }
                else if (c == '"')
                {
                    inQuotes = !inQuotes;
                    hasToken = true;
                }
                else if (char.IsWhiteSpace(c) && !inQuotes)
                {
                    if (hasToken)
                        result.Add(current.ToString());
                    current.Clear();
                    hasToken = false;
                }
                else
                {
                    current.Append(c);
                    hasToken = true;
                }
            }
            if (hasToken)
                result.Add(current.ToString());
            return result.ToArray();
        }

        public static string Quote(string argument)
        {
            if (string.IsNullOrEmpty(argument))
                return "\"\"";
            if (argument.IndexOfAny(new[] { ' ', '\t', '\n', '\v', '"' }) < 0)
                return argument;

            var sb = new StringBuilder("\"");
            var backslashes = 0;
            foreach (var c in argument)
            {
                if (c == '\\')
                {
                    backslashes++;
                    continue;
                }
                if (c == '"')
                {
                    sb.Append('\\', backslashes * 2 + 1);
                    sb.Append('"');
                }
                else
                {
                    sb.Append('\\', backslashes);
                    sb.Append(c);
                }
                backslashes = 0;
            }
            sb.Append('\\', backslashes * 2);
            sb.Append('"');
            return sb.ToString();
        }
    }
}
