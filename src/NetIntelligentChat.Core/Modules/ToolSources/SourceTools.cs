using System;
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
    /// Инструменты одного источника (<see cref="IChatToolSource"/>) для агента. Чат ограждает чужой код: инструменты получают префикс
    /// источника, запись идёт только через карточку с названием модуля, зависание обрывается по таймауту, любой сбой превращается
    /// в ответ-ошибку и не роняет беседу, число и размер описаний ограничены.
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
            _tools.ToolsChanged += (s, e) => ToolsChanged?.Invoke(this, EventArgs.Empty);
        }

        public event EventHandler ToolsChanged;

        /// <summary>Идентификатор источника: префикс имён инструментов.</summary>
        public string SourceId => _id;

        public string Title => _title;

        /// <summary>Все инструменты, в том числе скрытые в режиме «только чтение».</summary>
        public IReadOnlyList<McpToolDefinition> AllTools => _tools.AllTools;

        public IReadOnlyList<McpToolDefinition> ListTools() => _tools.ListTools();

        public string Describe(string toolName, JObject arguments) => _tools.Describe(toolName, arguments);

        public Task<McpToolResult> CallAsync(string name, JObject arguments, CancellationToken cancellation) =>
            _tools.CallAsync(name, arguments, cancellation);

        /// <summary>Просит источник объявить инструменты и собирает набор. Ошибка источника (исключение, неверное имя) выходит наружу: вызывающий покажет её пользователю.</summary>
        public static SourceTools Create(IChatToolSource source, WriteModeSwitch mode, IConfirmationService confirmations,
            Action<string, object> log = null, TimeSpan? callTimeout = null)
        {
            if (source == null)
                throw new ArgumentNullException(nameof(source));
            var id = source.Id;
            if (!ChatToolSourceRegistry.IsValidId(id))
                throw new ArgumentException("Идентификатор источника «" + id + "» недопустим.", nameof(source));
            var title = string.IsNullOrWhiteSpace(source.Title) ? id : source.Title.Trim();

            var set = new ToolSet(mode, confirmations, log);
            var result = new SourceTools(id, title, set, callTimeout ?? DefaultCallTimeout, log);
            source.DescribeTools(new Builder(result, set, log ?? ((e, d) => { })));
            return result;
        }

        private sealed class Builder : IChatToolBuilder
        {
            private readonly SourceTools _owner;
            private readonly ToolSet _set;
            private readonly HashSet<string> _names = new HashSet<string>(StringComparer.Ordinal);

            public Builder(SourceTools owner, ToolSet set, Action<string, object> log)
            {
                _owner = owner;
                _set = set;
                Log = (name, data) => log(name, data);
            }

            public Action<string, object> Log { get; }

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
                    throw new ArgumentException("Инструмент записи «" + name + "» объявлен без описания подтверждения (confirm): запись без карточки не допускается.", nameof(confirm));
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
                    throw new ArgumentException("Имя инструмента «" + name + "» недопустимо: латиница, цифры, «_» и «-», до " + MaxNameLength + " знаков.", nameof(name));
                if (!_names.Add(name))
                    throw new ArgumentException("Инструмент «" + name + "» объявлен дважды.", nameof(name));
                if (_names.Count > MaxTools)
                    throw new InvalidOperationException("У источника больше " + MaxTools + " инструментов: сократите набор.");
                return _owner._id + "_" + name;
            }

            private static string Clip(string text)
            {
                text = (text ?? "").Trim();
                return text.Length <= MaxDescriptionLength ? text : text.Substring(0, MaxDescriptionLength) + "…";
            }
        }

        private string Label(string tool) => "Модуль «" + _title + "»: " + tool;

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
                throw new ToolFailure("Модуль «" + _title + "» не смог описать действие для подтверждения (" + ex.GetType().Name + "). Изменение не выполнено.");
            }
            if (request == null)
                throw new ToolFailure("Модуль «" + _title + "» не описал действие для подтверждения. Изменение не выполнено.");
            // В заголовке карточки всегда видно, чей это инструмент: пользователь подтверждает действие модуля, а не самого приложения.
            return new ConfirmationRequest
            {
                Title = "Модуль «" + _title + "»: " + (string.IsNullOrWhiteSpace(request.Title) ? tool : request.Title),
                Lines = request.Lines ?? new string[0],
            };
        }

        private async Task<object> RunAsync(string tool, bool write, Func<JObject, CancellationToken, Task<object>> run, JObject args, CancellationToken cancellation)
        {
            using (var work = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            using (var wait = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            {
                // Task.Run: модуль, который блокирует поток синхронно, тоже не подвесит чат дольше таймаута.
                var task = Task.Run(() => run(args, work.Token));
                var finished = await Task.WhenAny(task, Task.Delay(_timeout, wait.Token)).ConfigureAwait(false);
                if (finished != task)
                {
                    cancellation.ThrowIfCancellationRequested();
                    work.Cancel();
                    var ignored = task.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                    _log?.Invoke("tool-source-timeout", new { source = _id, tool, seconds = (int)_timeout.TotalSeconds });
                    throw new ToolFailure("Модуль «" + _title + "» не ответил за " + (int)_timeout.TotalSeconds + " с." +
                                          (write ? " Результат изменения неизвестен: проверь данные, прежде чем повторять." : ""));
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
                    throw new ToolFailure("Модуль «" + _title + "»: инструмент " + tool + " завершился сбоем (" + ex.GetType().Name + "): " + message);
                }
            }
        }
    }
}
