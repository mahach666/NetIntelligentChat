using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Tools;

namespace NetIntelligentChat.Core.Extensibility
{
    /// <summary>
    /// Связь между модулями приложения и чатом без общей сборки. Модули приложения (плагины клиента) грузятся по порядку имён и не могут ссылаться
    /// на типы сборки, которая ещё не загружена: общая сборка контракта ломает загрузку модуля, если чат идёт позже. Поэтому связь устроена
    /// через общий словарь домена приложения, в котором лежат только типы из mscorlib: идентификатор источника и обработчик
    /// <c>Func&lt;string, CancellationToken, Task&lt;string&gt;&gt;</c>, который принимает запрос JSON и отвечает JSON. Кто бы ни загрузился первым, запись
    /// не теряется; без чата словарь просто лежит без читателя.
    /// <para>
    /// Исходники этого файла одинаковы у модуля (он их компилирует в свою сборку из пакета контракта) и у чата. Протокол: запросы
    /// <c>describe</c> (идентификатор, название, описание), <c>tools</c> (описание инструментов), <c>confirm</c> (текст карточки для инструмента
    /// записи), <c>call</c> (вызов). Версия протокола в имени ключа: новая версия получит новый ключ, старые модули продолжат работать.
    /// </para>
    /// </summary>
    public static class SharedToolSources
    {
        /// <summary>Ключ данных домена приложения (<see cref="AppDomain.GetData"/>). Версия протокола входит в имя.</summary>
        public const string DomainKey = "NetIntelligentChat.ToolSources.v1";

        /// <summary>Сколько чат ждёт ответ на служебные запросы (описание, инструменты, текст карточки); вызов инструмента ограничивает <c>SourceTools</c>.</summary>
        public static TimeSpan SetupTimeout { get; set; } = TimeSpan.FromSeconds(10);

        /// <summary>Как долго чат не повторяет описание источника, который не ответил или ответил мусором (окно настроек не должно зависать на каждом открытии).</summary>
        public static TimeSpan RetryAfterFailure { get; set; } = TimeSpan.FromSeconds(60);

        private const int MaxMessageChars = 300;
        private static readonly Regex IdPattern = new Regex("^[a-z][a-z0-9-]{1,19}$", RegexOptions.Compiled);

        private static readonly JsonSerializerSettings ResultSettings = new JsonSerializerSettings
        {
            // Те же правила, что у ToolJson чата: ответы инструментов приложения и модулей выглядят для модели одинаково.
            ContractResolver = new Newtonsoft.Json.Serialization.DefaultContractResolver
            {
                NamingStrategy = new Newtonsoft.Json.Serialization.CamelCaseNamingStrategy { ProcessDictionaryKeys = false },
            },
            NullValueHandling = NullValueHandling.Ignore,
            Formatting = Formatting.None,
        };

        /// <summary>Допустимый ли идентификатор источника: латинские строчные буквы, цифры и «-», начинается с буквы, 2–20 знаков.</summary>
        public static bool IsValidId(string id) => id != null && IdPattern.IsMatch(id);

        private static ConcurrentDictionary<string, Func<string, CancellationToken, Task<string>>> Table(bool create)
        {
            // AppDomain.CurrentDomain один на все модули клиента, поэтому он же служит замком создания словаря.
            lock (AppDomain.CurrentDomain)
            {
                var table = AppDomain.CurrentDomain.GetData(DomainKey) as ConcurrentDictionary<string, Func<string, CancellationToken, Task<string>>>;
                if (table == null && create)
                {
                    table = new ConcurrentDictionary<string, Func<string, CancellationToken, Task<string>>>(StringComparer.Ordinal);
                    AppDomain.CurrentDomain.SetData(DomainKey, table);
                }
                return table;
            }
        }

        // ---- сторона модуля ----

        /// <summary>Публикует источник для чата (заменяя источник с тем же идентификатором).</summary>
        public static void Publish(IChatToolSource source)
        {
            if (source == null)
                throw new ArgumentNullException(nameof(source));
            var id = source.Id;
            if (!IsValidId(id))
                throw new ArgumentException("Идентификатор источника «" + id + "» недопустим: латинские строчные буквы, цифры и «-», начинается с буквы, 2–20 знаков.", nameof(source));
            if (string.IsNullOrWhiteSpace(source.Title))
                throw new ArgumentException("У источника «" + id + "» нет названия (Title).", nameof(source));
            Table(true)[id] = new ModuleSide(source).HandleAsync;
        }

        /// <summary>Снимает публикацию. false: такого источника не было.</summary>
        public static bool Unpublish(string id)
        {
            var table = Table(false);
            return table != null && id != null && table.TryRemove(id, out var removed);
        }

        private sealed class ModuleSide
        {
            private sealed class Tool
            {
                public string Name;
                public string Description;
                public JObject Schema;
                public bool Write;
                public Func<JObject, ConfirmationRequest> Confirm;
                public Func<JObject, CancellationToken, Task<object>> Run;
            }

            private sealed class Capture : IChatToolBuilder
            {
                public List<Tool> Tools { get; } = new List<Tool>();

                public IChatToolBuilder Read(string name, string description, JObject schema, Func<JObject, CancellationToken, Task<object>> run)
                {
                    Tools.Add(new Tool { Name = name, Description = description, Schema = schema, Run = run });
                    return this;
                }

                public IChatToolBuilder Write(string name, string description, JObject schema, Func<JObject, ConfirmationRequest> confirm, Func<JObject, CancellationToken, Task<object>> run)
                {
                    Tools.Add(new Tool { Name = name, Description = description, Schema = schema, Write = true, Confirm = confirm, Run = run });
                    return this;
                }
            }

            private readonly IChatToolSource _source;
            private readonly object _gate = new object();
            private Dictionary<string, Tool> _tools = new Dictionary<string, Tool>(StringComparer.Ordinal);

            public ModuleSide(IChatToolSource source)
            {
                _source = source;
            }

            public async Task<string> HandleAsync(string request, CancellationToken cancellation)
            {
                JObject message;
                try
                {
                    message = JObject.Parse(request ?? "");
                }
                catch (JsonException)
                {
                    return new JObject { ["exception"] = "BadRequest", ["message"] = "Запрос не JSON." }.ToString(Formatting.None);
                }

                try
                {
                    switch ((string)message["op"])
                    {
                        case "describe":
                            return new JObject
                            {
                                ["protocol"] = 1,
                                ["id"] = _source.Id,
                                ["title"] = _source.Title,
                                ["description"] = _source.Description,
                            }.ToString(Formatting.None);
                        case "tools":
                            return Describe();
                        case "confirm":
                            return Confirm(message);
                        case "call":
                            return await CallAsync(message, cancellation).ConfigureAwait(false);
                        default:
                            return new JObject { ["exception"] = "BadRequest", ["message"] = "Неизвестный запрос: " + (string)message["op"] }.ToString(Formatting.None);
                    }
                }
                catch (ToolFailure ex)
                {
                    return new JObject { ["failure"] = ex.Message, ["declined"] = ex.Declined }.ToString(Formatting.None);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    var text = (ex.Message ?? "").Replace("\r", " ").Replace("\n", " ");
                    return new JObject { ["exception"] = ex.GetType().Name, ["message"] = text.Length <= MaxMessageChars ? text : text.Substring(0, MaxMessageChars) + "…" }.ToString(Formatting.None);
                }
            }

            private string Describe()
            {
                var capture = new Capture();
                _source.DescribeTools(capture);
                var tools = new Dictionary<string, Tool>(StringComparer.Ordinal);
                foreach (var tool in capture.Tools)
                {
                    if (tool.Name == null || !tools.ContainsKey(tool.Name))
                        tools[tool.Name ?? ""] = tool;
                    else
                        throw new ArgumentException("Инструмент «" + tool.Name + "» объявлен дважды.");
                }
                lock (_gate)
                    _tools = tools;
                return new JObject
                {
                    ["tools"] = new JArray(capture.Tools.Select(t => new JObject
                    {
                        ["name"] = t.Name,
                        ["description"] = t.Description,
                        ["schema"] = t.Schema,
                        ["write"] = t.Write,
                    })),
                }.ToString(Formatting.None);
            }

            private Tool Find(JObject message)
            {
                var name = (string)message["tool"];
                lock (_gate)
                {
                    if (name != null && _tools.TryGetValue(name, out var known))
                        return known;
                }
                // Модуль перезапустили или набор ещё не запрашивали: объявляем заново.
                Describe();
                lock (_gate)
                {
                    if (name != null && _tools.TryGetValue(name, out var found))
                        return found;
                }
                throw new ToolFailure("Инструмента «" + name + "» у модуля нет.");
            }

            private string Confirm(JObject message)
            {
                var tool = Find(message);
                if (!tool.Write || tool.Confirm == null)
                    return new JObject { ["none"] = true }.ToString(Formatting.None);
                var request = tool.Confirm(message["arguments"] as JObject ?? new JObject());
                if (request == null)
                    return new JObject { ["none"] = true }.ToString(Formatting.None);
                return new JObject { ["title"] = request.Title, ["lines"] = new JArray(request.Lines ?? new string[0]) }.ToString(Formatting.None);
            }

            private async Task<string> CallAsync(JObject message, CancellationToken cancellation)
            {
                var tool = Find(message);
                var result = await tool.Run(message["arguments"] as JObject ?? new JObject(), cancellation).ConfigureAwait(false);
                var response = new JObject();
                if (result is string text)
                    response["text"] = text;
                else if (result == null)
                    response["text"] = "";
                else
                    response["json"] = JToken.Parse(JsonConvert.SerializeObject(result, ResultSettings));
                return response.ToString(Formatting.None);
            }
        }

        // ---- сторона чата ----

        /// <summary>Источники, которые опубликовали модули приложения: по одному на идентификатор, в порядке идентификаторов. Недоступный источник пропускается.</summary>
        public static IReadOnlyList<IChatToolSource> Discover()
        {
            var table = Table(false);
            if (table == null)
                return new IChatToolSource[0];
            var result = new List<IChatToolSource>();
            foreach (var pair in table.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                var source = Bridge(pair.Key, pair.Value);
                if (source != null)
                    result.Add(source);
            }
            return result;
        }

        private static Bridged Bridge(string id, Func<string, CancellationToken, Task<string>> handler)
        {
            lock (Bridges)
            {
                if (Bridges.TryGetValue(handler, out var entry))
                {
                    if (entry.Source != null || DateTime.UtcNow - entry.FailedAt < RetryAfterFailure)
                        return entry.Source;
                    Bridges.Remove(handler);
                }
                var created = Bridged.TryCreate(id, handler);
                Bridges.Add(handler, new Entry { Source = created, FailedAt = created == null ? DateTime.UtcNow : DateTime.MinValue });
                return created;
            }
        }

        private sealed class Entry
        {
            public Bridged Source;
            public DateTime FailedAt;
        }

        // Один посредник на обработчик: описание запрашивается один раз, пока модуль не заменит обработчик; неудача помнится RetryAfterFailure.
        private static readonly ConditionalWeakTable<Func<string, CancellationToken, Task<string>>, Entry> Bridges =
            new ConditionalWeakTable<Func<string, CancellationToken, Task<string>>, Entry>();

        private sealed class Bridged : IChatToolSource
        {
            private readonly Func<string, CancellationToken, Task<string>> _handler;

            private Bridged(string id, string title, string description, Func<string, CancellationToken, Task<string>> handler)
            {
                Id = id;
                Title = title;
                Description = description;
                _handler = handler;
            }

            public string Id { get; }
            public string Title { get; }
            public string Description { get; }

            public static Bridged TryCreate(string id, Func<string, CancellationToken, Task<string>> handler)
            {
                try
                {
                    var probe = new Bridged(id, id, null, handler);
                    var info = probe.Ask(new JObject { ["op"] = "describe" });
                    var title = (string)info["title"];
                    if (!IsValidId(id) || string.IsNullOrWhiteSpace(title))
                        return null;
                    return new Bridged(id, title.Trim(), (string)info["description"], handler);
                }
                catch (Exception)
                {
                    return null;
                }
            }

            public void DescribeTools(IChatToolBuilder tools)
            {
                var response = Ask(new JObject { ["op"] = "tools" });
                foreach (var token in response["tools"] as JArray ?? new JArray())
                {
                    var tool = (JObject)token;
                    var name = (string)tool["name"];
                    var description = (string)tool["description"];
                    var schema = tool["schema"] as JObject;
                    if ((bool?)tool["write"] == true)
                        tools.Write(name, description, schema, args => ConfirmRequest(name, args), (args, ct) => CallAsync(name, args, ct));
                    else
                        tools.Read(name, description, schema, (args, ct) => CallAsync(name, args, ct));
                }
            }

            private ConfirmationRequest ConfirmRequest(string tool, JObject args)
            {
                var response = Ask(new JObject { ["op"] = "confirm", ["tool"] = tool, ["arguments"] = args });
                if ((bool?)response["none"] == true)
                    return null;
                return new ConfirmationRequest
                {
                    Title = (string)response["title"],
                    Lines = (response["lines"] as JArray ?? new JArray()).Select(l => (string)l).ToArray(),
                };
            }

            private async Task<object> CallAsync(string tool, JObject args, CancellationToken cancellation)
            {
                var raw = await _handler(new JObject { ["op"] = "call", ["tool"] = tool, ["arguments"] = args }.ToString(Formatting.None), cancellation).ConfigureAwait(false);
                var response = Parse(raw);
                if (response["text"] != null)
                    return (string)response["text"];
                return response["json"]?.ToString(Formatting.None) ?? "";
            }

            // Служебные запросы короткие и не касаются потока интерфейса: ждём их из любого потока, не дольше SetupTimeout.
            private JObject Ask(JObject request)
            {
                var task = Task.Run(() => _handler(request.ToString(Formatting.None), CancellationToken.None));
                if (!task.Wait(SetupTimeout))
                    throw new TimeoutException("Модуль не ответил за " + (int)SetupTimeout.TotalSeconds + " с.");
                return Parse(task.Result);
            }

            private static JObject Parse(string raw)
            {
                JObject response;
                try
                {
                    response = JObject.Parse(raw ?? "");
                }
                catch (JsonException)
                {
                    throw new InvalidOperationException("Модуль ответил не JSON.");
                }
                if (response["failure"] != null)
                    throw new ToolFailure((string)response["failure"], (bool?)response["declined"] == true);
                if (response["exception"] != null)
                    throw new InvalidOperationException((string)response["exception"] + ": " + (string)response["message"]);
                return response;
            }
        }
    }
}
