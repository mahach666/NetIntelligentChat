using NetIntelligentChat.Core.Rpc;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace NetIntelligentChat.Core.Rpc
{
    /// <summary>The language the chat and an engine speak over the standard streams.</summary>
    public enum EngineProtocol
    {
        /// <summary>Agent Client Protocol (JSON-RPC).</summary>
        Acp,

        /// <summary>The message stream of the <c>claude</c> program (<c>--output-format stream-json</c>); it has no ACP mode of its own.</summary>
        ClaudeStream,
    }

    /// <summary>How to start an engine: the executable, the arguments, the environment.</summary>
    public sealed class EngineLaunch
    {
        public EngineProtocol Protocol { get; set; }

        public string DisplayName { get; set; }
        public string FileName { get; set; }
        public string[] Arguments { get; set; } = new string[0];
        public string WorkingDirectory { get; set; }

        /// <summary>Environment variables on top of the inherited ones. A null value removes the variable from the engine's environment.</summary>
        public IDictionary<string, string> Environment { get; set; } = new Dictionary<string, string>();

        /// <summary>Values that must not be written to the log (provider keys).</summary>
        public IList<string> SecretValues { get; set; } = new List<string>();

        /// <summary>true: the model is chosen by the configuration or the environment, session/set_model is not needed.</summary>
        public bool ModelAppliedByConfig { get; set; }

        /// <summary>true: the models the session offers are named differently from the model setting (Goose: "gpt-4o" against "provider/gpt-4o"), so they are neither remembered nor offered.</summary>
        public bool SessionModelIdsDiffer { get; set; }

        /// <summary>
        /// true: the launch was set up by us (shell tools and file edits are forbidden by the configuration), so the engine's permission requests
        /// can be answered automatically: the write confirmation is given by the card in the host. false for engines that are not ours.
        /// </summary>
        public bool RestrictedByUs { get; set; }

        /// <summary>true: the host's system prompt is delivered by the engine's configuration. Otherwise it is added to the first request.</summary>
        public bool SystemPromptDelivered { get; set; }

        /// <summary>
        /// A console sign-in of the program that does not go through ACP: the program's own file (and the npx part, if it runs through npx) with the
        /// catalog's sign-in arguments. Null: the catalog has none for this engine.
        /// </summary>
        public EngineLaunch ConsoleSignIn { get; set; }

        /// <summary>For a console sign-in launch: what the user has to do in the window that opens (English text, shown before it starts). Null: nothing to add.</summary>
        public string SignInNote { get; set; }

        /// <summary>Identifiers of the ACP sign-in methods the chat may run; null: all. See <see cref="Acp.CliEngine.AuthMethods"/>.</summary>
        public string[] AllowedAuthMethods { get; set; }

        /// <summary>true: the program is an npm package and runs on Node.js (the check of the settings window looks at how that Node.js trusts certificates).</summary>
        public bool NodeBased { get; set; }

        /// <summary>Secure hosts the program talks to (see <c>CliEngine.Hosts</c>); empty: the certificate test uses the npm registry.</summary>
        public string[] Hosts { get; set; } = new string[0];
    }

    /// <summary>The engine's child process with redirected streams. It ends together with the chat and its descendants.</summary>
    public sealed class EngineProcess : IDisposable
    {
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
        private const int StderrLines = 60;

        private readonly Process _process;
        private readonly object _gate = new object();
        private readonly Queue<string> _stderr = new Queue<string>();
        private readonly TaskCompletionSource<bool> _stderrClosed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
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

        /// <summary>The engine ended by itself or was stopped.</summary>
        public event EventHandler Exited;

        public static EngineProcess Start(EngineLaunch launch)
        {
            var fileName = launch.FileName;
            var arguments = ArgumentQuoting.Join(launch.Arguments ?? new string[0]);

            // npm installs .cmd wrappers, only the command processor can run them.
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
                StandardErrorEncoding = CommandProcessor.RawBytes, // see OnStderr
            };
            ApplyEnvironment(info, launch.Environment);
            CommandProcessor.FitPath(info);

            var process = new Process { StartInfo = info, EnableRaisingEvents = true };
            var engine = new EngineProcess(process);
            process.ErrorDataReceived += (s, e) => engine.OnStderr(e.Data);
            process.Exited += (s, e) => engine.Exited?.Invoke(engine, EventArgs.Empty);
            process.Start();
            process.BeginErrorReadLine();
            // A stdin stream without a BOM: the protocol is line-based, and extra bytes at the start break parsing in some engines.
            engine._input = new StreamWriter(process.StandardInput.BaseStream, Utf8) { AutoFlush = true, NewLine = "\n" };
            return engine;
        }

        /// <summary>The engine's variables on top of the inherited ones; a null value removes the variable.</summary>
        internal static void ApplyEnvironment(ProcessStartInfo info, IDictionary<string, string> environment)
        {
            foreach (var pair in environment ?? new Dictionary<string, string>())
            {
                if (pair.Value == null)
                    info.EnvironmentVariables.Remove(pair.Key);
                else
                    info.EnvironmentVariables[pair.Key] = pair.Value;
            }
        }

        /// <summary>The last stderr lines: the reason for a crash, for the user and the log.</summary>
        public string RecentStderr()
        {
            lock (_gate)
                return string.Join("\n", _stderr);
        }

        // Node.js and .NET: "    at name (file.js:1:2)", "   at Type.Method() in file.cs:line 5"
        private static readonly Regex StackFrame = new Regex(@"^\s+at\s.*(\)|:\d+|:line \d+)( \{)?$", RegexOptions.Compiled);

        /// <summary>
        /// The last lines a program printed, for a message to the user. The frames of a stack are left out: they stand below the reason and would push it out.
        /// </summary>
        internal static string LastLines(string output, int count)
        {
            var lines = (output ?? "").Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToArray();
            var reason = lines.Where(l => !StackFrame.IsMatch(l)).ToArray();
            if (reason.Length == 0)
                reason = lines;
            return string.Join("\n", reason.Skip(Math.Max(0, reason.Length - count)));
        }

        // stdout and stderr are drained independently. A child may keep stderr open after the peer closes.
        internal async Task<string> FinalStderrAsync()
        {
            await Task.WhenAny(_stderrClosed.Task, Task.Delay(TimeSpan.FromSeconds(1))).ConfigureAwait(false);
            return RecentStderr();
        }

        public event Action<string> StderrLine;

        private void OnStderr(string line)
        {
            if (line == null)
            {
                _stderrClosed.TrySetResult(true);
                return;
            }
            line = CommandProcessor.DecodeLine(line);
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
                // The process has already ended.
            }
            try
            {
                _process.Dispose();
            }
            catch (InvalidOperationException)
            {
            }
        }

        internal static void KillTree(Process process)
        {
            if (System.Environment.OSVersion.Platform == PlatformID.Win32NT)
            {
                // OpenCode starts a helper process: kill the whole tree, otherwise it stays hanging.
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
                    // No taskkill: fall back to a plain termination.
                }
            }
            process.Kill();
        }
    }

    /// <summary>Joins command line arguments by the Windows rules (CommandLineToArgvW).</summary>
    public static class ArgumentQuoting
    {
        public static string Join(IEnumerable<string> arguments) => string.Join(" ", arguments.Select(Quote));

        /// <summary>Splits an arguments string typed by the user in the settings: spaces separate, double quotes group.</summary>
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
