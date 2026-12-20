using System;
using NetIntelligentChat.Core.Localization;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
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
        public static readonly TimeSpan DefaultCallTimeout = TimeSpan.FromSeconds(120);

        private static readonly Regex NamePattern = new Regex("^[A-Za-z0-9_-]{1,40}$", RegexOptions.Compiled);

        private readonly string _id;
        private readonly string _title;
        private readonly TimeSpan _timeout;
        private readonly Action<string, object> _log;
        private readonly ToolSet _tools;

        private SourceTools(string id, string title, ToolSet tools, TimeSpan timeout, Action<string, object> log)
        {
            _id = id;
            _title = title;
            _tools = tools;
            _timeout = timeout;
            _log = log;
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
            Action<string, object> log = null, TimeSpan? callTimeout = null)
        {
            if (source == null)
                throw new ArgumentNullException(nameof(source));
            var id = source.Id;
            if (!ChatToolSourceRegistry.IsValidId(id))
                throw new ArgumentException("The source identifier “" + id + "” is invalid.", nameof(source));
            var title = string.IsNullOrWhiteSpace(source.Title) ? id : source.Title.Trim();

            var set = new ToolSet(mode, confirmations, log);
            var result = new SourceTools(id, title, set, callTimeout ?? DefaultCallTimeout, log);
            source.DescribeTools(new Builder(result, set));
            return result;
        }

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
                _set.Read(full, Clip(description), schema, (args, ct) => _owner.RunAsync(name, false, run, args, ct), args => _owner.Label(name));
                return this;
            }

            public IChatToolBuilder Write(string name, string description, JObject schema, Func<JObject, ConfirmationRequest> confirm,
                Func<JObject, CancellationToken, Task<object>> run)
            {
                if (confirm == null)
                    throw new ArgumentException("The write tool “" + name + "” is declared without a confirmation description (confirm): writing without a card is not allowed.", nameof(confirm));
                var full = Reserve(name, run);
                _set.Write(full, Clip(description), schema, args => _owner.Confirm(name, confirm, args),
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

            private static string Clip(string text)
            {
                text = (text ?? "").Trim();
                return text.Length <= MaxDescriptionLength ? text : text.Substring(0, MaxDescriptionLength) + "…";
            }
        }

        private string Label(string tool) => Loc.F("Module “{0}”: {1}", _title, tool);

        private ConfirmationRequest Confirm(string tool, Func<JObject, ConfirmationRequest> confirm, JObject args)
        {
            ConfirmationRequest request;
            try
            {
                request = confirm(args);
            }
            catch (ToolFailure)
            {
                throw;
            }
            catch (Exception ex)
            {
                _log?.Invoke("tool-source-exception", new { source = _id, tool, stage = "confirm", type = ex.GetType().Name });
                throw new ToolFailure("Module “" + _title + "” could not describe the action for confirmation (" + ex.GetType().Name + "). The change was not made.");
            }
            if (request == null)
                throw new ToolFailure("Module “" + _title + "” did not describe the action for confirmation. The change was not made.");
            // The card title always shows whose tool it is: the user confirms an action of a module, not of the application itself.
            return new ConfirmationRequest
            {
                Title = Loc.F("Module “{0}”: {1}", _title, string.IsNullOrWhiteSpace(request.Title) ? tool : request.Title),
                Lines = request.Lines ?? new string[0],
            };
        }

        private async Task<object> RunAsync(string tool, bool write, Func<JObject, CancellationToken, Task<object>> run, JObject args, CancellationToken cancellation)
        {
            using (var work = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            using (var wait = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            {
                // Task.Run: a module that blocks the thread synchronously will not hang the chat for longer than the timeout either.
                var task = Task.Run(() => run(args, work.Token));
                var finished = await Task.WhenAny(task, Task.Delay(_timeout, wait.Token)).ConfigureAwait(false);
                if (finished != task)
                {
                    cancellation.ThrowIfCancellationRequested();
                    work.Cancel();
                    var ignored = task.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                    _log?.Invoke("tool-source-timeout", new { source = _id, tool, seconds = (int)_timeout.TotalSeconds });
                    throw new ToolFailure("Module “" + _title + "” did not answer within " + (int)_timeout.TotalSeconds + " s." +
                                          (write ? " The result of the change is unknown: check the data before repeating." : ""));
                }

                wait.Cancel();
                try
                {
                    return await task.ConfigureAwait(false);
                }
                catch (ToolFailure)
                {
                    throw;
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    _log?.Invoke("tool-source-exception", new { source = _id, tool, stage = "run", type = ex.GetType().Name });
                    var message = (ex.Message ?? "").Replace("\r", " ").Replace("\n", " ");
                    if (message.Length > 300)
                        message = message.Substring(0, 300) + "…";
                    throw new ToolFailure("Module “" + _title + "”: tool " + tool + " failed (" + ex.GetType().Name + "): " + message);
                }
            }
        }
    }
}
