using System;
using NetIntelligentChat.Core.Localization;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Extensibility;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Tools;

namespace NetIntelligentChat.Core.Modules
{
    /// <summary>
    /// The tools of one source (<see cref="IChatToolSource"/>) for the agent. The chat fences in foreign code: the tools get the source's
    /// prefix, writing goes only through a card with the module's name, a hang is cut off by a timeout, any failure turns
    /// into an error answer and does not break the conversation, the number and size of the descriptions are limited.
    /// </summary>
    public sealed class SourceTools : IMcpToolProvider, IToolDescriber
    {
        public const int MaxTools = 50;
        public const int MaxNameLength = 40;
        public const int MaxDescriptionLength = 1000;
        public const int MaxCardLines = 20;
        public const int MaxCardLineLength = 200;
        public static readonly TimeSpan DefaultCallTimeout = TimeSpan.FromSeconds(120);

        /// <summary>How long a module may take to finish after its work in the application is done, when the time of the call is already over.</summary>
        private static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(2);

        private static readonly Regex NamePattern = new Regex("^[A-Za-z0-9_-]{1,40}$", RegexOptions.Compiled);

        private readonly string _id;
        private readonly string _title;
        private readonly TimeSpan _timeout;
        private readonly Action<string, object> _log;
        private readonly IHostCallExecutor _executor;
        private readonly ToolSet _tools;

        private SourceTools(string id, string title, ToolSet tools, TimeSpan timeout, Action<string, object> log, IHostCallExecutor executor)
        {
            _id = id;
            _title = title;
            _tools = tools;
            _timeout = timeout;
            _log = log;
            _executor = executor;
        }

        public event EventHandler ToolsChanged
        {
            add => _tools.ToolsChanged += value;
            remove => _tools.ToolsChanged -= value;
        }

        /// <summary>The source identifier: the prefix of the tool names.</summary>
        public string SourceId => _id;

        public string Title => _title;

        /// <summary>All tools, including those hidden in read only mode.</summary>
        public IReadOnlyList<McpToolDefinition> AllTools => _tools.AllTools;

        public IReadOnlyList<McpToolDefinition> ListTools() => _tools.ListTools();

        public string Describe(string toolName, JObject arguments) => _tools.Describe(toolName, arguments);

        public Task<McpToolResult> CallAsync(string name, JObject arguments, CancellationToken cancellation) =>
            _tools.CallAsync(name, arguments, cancellation);

        /// <summary>Asks the source to declare its tools and builds the set. A source error (an exception, a wrong name) goes outward: the caller shows it to the user.</summary>
        public static SourceTools Create(IChatToolSource source, WriteModeSwitch mode, IConfirmationService confirmations,
            Action<string, object> log = null, TimeSpan? callTimeout = null) =>
            Create(source, mode, confirmations, log, callTimeout, null);

        /// <param name="executor">Runs the <see cref="HostCalls"/> of the source; null: the application does not offer them.</param>
        internal static SourceTools Create(IChatToolSource source, WriteModeSwitch mode, IConfirmationService confirmations,
            Action<string, object> log, TimeSpan? callTimeout, IHostCallExecutor executor)
        {
            if (source == null)
                throw new ArgumentNullException(nameof(source));
            var id = source.Id;
            if (!ChatToolSourceRegistry.IsValidId(id))
                throw new ArgumentException("The source identifier “" + id + "” is invalid.", nameof(source));
            var title = string.IsNullOrWhiteSpace(source.Title) ? id : source.Title.Trim();

            var set = new ToolSet(mode, confirmations, log);
            var result = new SourceTools(id, title, set, callTimeout ?? DefaultCallTimeout, log, executor);
            source.DescribeTools(new Builder(result, set));
            return result;
        }

        internal static string Clip(string text, int limit) => text.Length <= limit ? text : text.Substring(0, limit) + "…";

        private sealed class Builder : IChatToolBuilder
        {
            private readonly SourceTools _owner;
            private readonly ToolSet _set;
            private readonly HashSet<string> _names = new HashSet<string>(StringComparer.Ordinal);

            public Builder(SourceTools owner, ToolSet set)
            {
                _owner = owner;
                _set = set;
            }

            public IChatToolBuilder Read(string name, string description, JObject schema, Func<JObject, CancellationToken, Task<object>> run)
            {
                var full = Reserve(name, run);
                _set.Read(full, Clipped(description), schema, (args, ct) => _owner.RunAsync(name, false, run, args, ct), args => _owner.Label(name));
                return this;
            }

            public IChatToolBuilder Write(string name, string description, JObject schema, Func<JObject, ConfirmationRequest> confirm,
                Func<JObject, CancellationToken, Task<object>> run)
            {
                Func<JObject, CancellationToken, Task<ConfirmationRequest>> later = null;
                if (confirm != null)
                    later = (args, ct) => Task.FromResult(confirm(args));
                return Write(name, description, schema, later, run);
            }

            public IChatToolBuilder Write(string name, string description, JObject schema, Func<JObject, CancellationToken, Task<ConfirmationRequest>> confirm,
                Func<JObject, CancellationToken, Task<object>> run)
            {
                if (confirm == null)
                    throw new ArgumentException("The write tool “" + name + "” is declared without a confirmation description (confirm): writing without a card is not allowed.", nameof(confirm));
                var full = Reserve(name, run);
                _set.WriteAsync(full, Clipped(description), schema, (args, ct) => _owner.ConfirmAsync(name, confirm, args, ct),
                    (args, ct) => _owner.RunAsync(name, true, run, args, ct), args => _owner.Label(name));
                return this;
            }

            private string Reserve(string name, object run)
            {
                if (run == null)
                    throw new ArgumentNullException(nameof(run));
                if (name == null || !NamePattern.IsMatch(name))
                    throw new ArgumentException("The tool name “" + name + "” is invalid: Latin letters, digits, \"_\" and \"-\", up to " + MaxNameLength + " characters.", nameof(name));
                if (!_names.Add(name))
                    throw new ArgumentException("The tool “" + name + "” is declared twice.", nameof(name));
                if (_names.Count > MaxTools)
                    throw new InvalidOperationException("The source has more than " + MaxTools + " tools: reduce the set.");
                return _owner._id + "_" + name;
            }

            private static string Clipped(string text) => Clip((text ?? "").Trim(), MaxDescriptionLength);
        }

        private string Label(string tool) => Loc.F("Module “{0}”: {1}", _title, tool);

        private async Task<ConfirmationRequest> ConfirmAsync(string tool, Func<JObject, CancellationToken, Task<ConfirmationRequest>> confirm, JObject args, CancellationToken cancellation)
        {
            ConfirmationRequest request;
            using (var scope = new HostCallScope(_executor, new HostCall(_id, _title, tool, true, true)))
            {
                try
                {
                    request = await WaitAsync(scope, ct => confirm(args, ct), cancellation).ConfigureAwait(false);
                }
                catch (ToolFailure)
                {
                    throw;
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                {
                    throw;
                }
                catch (TimeoutException) when (scope.Expired)
                {
                    throw new ToolFailure("Module “" + _title + "” did not describe the action for confirmation within " + (int)_timeout.TotalSeconds + " s" +
                                          (scope.Requested && !scope.Started ? ": the application was busy" : "") + ". The change was not made.");
                }
                catch (Exception ex)
                {
                    _log?.Invoke("tool-source-exception", new { source = _id, tool, stage = "confirm", type = ex.GetType().Name });
                    throw new ToolFailure("Module “" + _title + "” could not describe the action for confirmation (" + ex.GetType().Name + "). The change was not made.");
                }
            }
            if (request == null)
                throw new ToolFailure("Module “" + _title + "” did not describe the action for confirmation. The change was not made.");
            // The card title always shows whose tool it is: the user confirms an action of a module, not of the application itself.
            return new ConfirmationRequest
            {
                Title = Loc.F("Module “{0}”: {1}", _title, string.IsNullOrWhiteSpace(request.Title) ? tool : CardLine(request.Title)),
                Lines = CardLines(request.Lines),
                AlwaysAsk = request.AlwaysAsk,
            };
        }

        /// <summary>A long card would push the buttons out of sight; what does not fit is counted, not dropped silently.</summary>
        private static string[] CardLines(IReadOnlyCollection<string> lines)
        {
            if (lines == null)
                return new string[0];
            var shown = lines.Take(MaxCardLines).Select(CardLine).ToList();
            if (lines.Count > MaxCardLines)
                shown.Add(Loc.F("… and {0} more", lines.Count - MaxCardLines));
            return shown.ToArray();
        }

        private static string CardLine(string text) => Clip((text ?? "").Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' '), MaxCardLineLength);

        private async Task<object> RunAsync(string tool, bool write, Func<JObject, CancellationToken, Task<object>> run, JObject args, CancellationToken cancellation)
        {
            using (var scope = new HostCallScope(_executor, new HostCall(_id, _title, tool, write, false)))
            {
                try
                {
                    return WithNotes(await WaitAsync(scope, ct => run(args, ct), cancellation).ConfigureAwait(false), scope.Call.Notes);
                }
                catch (ToolFailure ex) when (scope.Call.Notes.Count > 0)
                {
                    throw new ToolFailure(ex.Message + NoteText(scope), ex.Declined);
                }
                catch (ToolFailure)
                {
                    throw;
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                {
                    throw;
                }
                catch (TimeoutException) when (scope.Expired)
                {
                    var seconds = (int)_timeout.TotalSeconds;
                    _log?.Invoke("tool-source-timeout", new { source = _id, tool, seconds, scope.Requested, scope.Started });
                    if (scope.Requested && !scope.Started)
                        throw new ToolFailure("The application was busy and did not start the work of module “" + _title + "” within " + seconds + " s (a dialog may be open in it)." +
                                              (write ? " The work was withdrawn from the queue, the module changed nothing in the application." : ""));
                    throw new ToolFailure("Module “" + _title + "” did not answer within " + seconds + " s." +
                                          (write ? " The result of the change is unknown: check the data before repeating." : "") + NoteText(scope));
                }
                catch (Exception ex)
                {
                    _log?.Invoke("tool-source-exception", new { source = _id, tool, stage = "run", type = ex.GetType().Name });
                    var message = Clip((ex.Message ?? "").Replace("\r", " ").Replace("\n", " "), 300);
                    throw new ToolFailure("Module “" + _title + "”: tool " + tool + " failed (" + ex.GetType().Name + "): " + message + NoteText(scope));
                }
            }
        }

        private static string NoteText(HostCallScope scope) => string.Concat(scope.Call.Notes.Select(n => " " + n));

        /// <summary>The application's remarks go next to the module's answer, so the answer stays valid JSON.</summary>
        private static object WithNotes(object result, IReadOnlyList<string> notes)
        {
            if (notes.Count == 0)
                return result;
            var value = result;
            var text = (result as string)?.TrimStart();
            if (text != null && (text.StartsWith("{", StringComparison.Ordinal) || text.StartsWith("[", StringComparison.Ordinal)))
            {
                try
                {
                    JToken.Parse(text);
                    value = new JRaw(text);
                }
                catch (JsonException)
                {
                    // Not JSON after all: it stays a text.
                }
            }
            return new { result = value, applicationNotes = notes };
        }

        /// <summary>
        /// Runs a part of the module and waits no longer than the timeout. When the time is over, work that still waits for the application is withdrawn; work the application
        /// is just doing is waited for once more, because its outcome is worth more to the model than "unknown". Throws <see cref="TimeoutException"/> with <see cref="HostCallScope.Expired"/>.
        /// </summary>
        private async Task<T> WaitAsync<T>(HostCallScope scope, Func<CancellationToken, Task<T>> part, CancellationToken cancellation)
        {
            using (var work = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            using (var wait = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            {
                // Task.Run: a module that blocks the thread synchronously will not hang the chat for longer than the timeout either.
                var task = Task.Run(() =>
                {
                    HostCalls.Token = scope.Token;
                    return part(work.Token);
                });
                if (await Task.WhenAny(task, Task.Delay(_timeout, wait.Token)).ConfigureAwait(false) == task)
                {
                    wait.Cancel();
                    return await task.ConfigureAwait(false);
                }

                var ignored = task.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                var idle = scope.CloseAsync();
                work.Cancel();
                cancellation.ThrowIfCancellationRequested();
                if (scope.Started)
                {
                    await Task.WhenAny(idle, Task.Delay(_timeout, wait.Token)).ConfigureAwait(false);
                    await Task.WhenAny(task, Task.Delay(SettleTime, wait.Token)).ConfigureAwait(false);
                    cancellation.ThrowIfCancellationRequested();
                }
                if (task.Status == TaskStatus.RanToCompletion)
                {
                    wait.Cancel();
                    return await task.ConfigureAwait(false);
                }
                // What the module reports after its work was cut off is the consequence, not the reason.
                scope.Expired = true;
                throw new TimeoutException();
            }
        }
    }
}
