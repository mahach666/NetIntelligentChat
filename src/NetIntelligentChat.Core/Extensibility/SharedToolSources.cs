using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Tools;
using HostExecutor = System.Func<System.Func<object, object>, string, System.Threading.CancellationToken, System.Threading.Tasks.Task<object>>;

namespace NetIntelligentChat.Core.Extensibility
{
    /// <summary>
    /// The link between the application's modules and the chat without a shared assembly. The application's modules (client plugins) are loaded in name order and cannot reference
    /// the types of an assembly that is not loaded yet: a shared contract assembly breaks the loading of a module if the chat comes later. So the link goes
    /// through a shared dictionary of the application domain that holds only mscorlib types: the source identifier and a handler
    /// <c>Func&lt;string, CancellationToken, Task&lt;string&gt;&gt;</c> that takes a JSON request and answers with JSON. Whoever loads first, the registration
    /// is not lost; without a chat the dictionary just lies there with no reader.
    /// <para>
    /// The sources of this file are the same in the module (it compiles them into its own assembly from the contract package) and in the chat. The protocol: requests
    /// <c>describe</c> (identifier, title, description), <c>tools</c> (tool descriptions), <c>confirm</c> (the card text for a write
    /// tool), <c>call</c> (a call). A <c>confirm</c> or <c>call</c> request may carry <c>host</c>, the token of <see cref="HostCalls"/>. The protocol version is in
    /// the key name: a new version gets a new key, old modules keep working.
    /// </para>
    /// <para>
    /// The contract files are compiled into foreign projects: they stay within C# 7.3 and within the members that Newtonsoft.Json has had since 9.0.1.
    /// </para>
    /// </summary>
    public static class SharedToolSources
    {
        /// <summary>The key of the application domain data (<see cref="AppDomain.GetData"/>). The protocol version is part of the name.</summary>
        public const string DomainKey = "NetIntelligentChat.ToolSources.v1";

        /// <summary>How long the chat waits for the description of a source and of its tools; a tool call and the card text are limited by <c>SourceTools</c>.</summary>
        public static TimeSpan SetupTimeout { get; set; } = TimeSpan.FromSeconds(10);

        /// <summary>How long the chat does not repeat the description of a source that did not answer or answered garbage (the settings window must not wait at every opening).</summary>
        public static TimeSpan RetryAfterFailure { get; set; } = TimeSpan.FromSeconds(60);

        private const int MaxMessageChars = 300;
        private static readonly Regex IdPattern = new Regex("^[a-z][a-z0-9-]{1,19}$", RegexOptions.Compiled);
        private static readonly JsonConverter[] NoConverters = new JsonConverter[0];

        private static readonly JsonSerializerSettings ResultSettings = new JsonSerializerSettings
        {
            // The same rules as the chat's ToolJson: the answers of the application's tools and of the modules look the same to the model.
            ContractResolver = new Newtonsoft.Json.Serialization.DefaultContractResolver
            {
                NamingStrategy = new Newtonsoft.Json.Serialization.CamelCaseNamingStrategy { ProcessDictionaryKeys = false },
            },
            NullValueHandling = NullValueHandling.Ignore,
            Formatting = Formatting.None,
        };

        /// <summary>Whether a source identifier is valid: lowercase Latin letters, digits and "-", starts with a letter, 2–20 characters.</summary>
        public static bool IsValidId(string id) => id != null && IdPattern.IsMatch(id);

        private static ConcurrentDictionary<string, Func<string, CancellationToken, Task<string>>> Table(bool create)
        {
            // AppDomain.CurrentDomain is one for all modules of the host, so it also serves as the lock for creating the dictionary.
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

        /// <summary>
        /// JSON text without line breaks. Not <c>JToken.ToString(Formatting)</c>: Newtonsoft.Json 13.0.4 has overloads that 13.0.3 lacks, so a module built against
        /// 13.0.4 would fail in an application that loaded an older copy. This overload is there in every version.
        /// </summary>
        private static string Text(JToken token)
        {
            using (var text = new StringWriter(CultureInfo.InvariantCulture))
            using (var writer = new JsonTextWriter(text) { Formatting = Formatting.None })
            {
                token.WriteTo(writer, NoConverters);
                return text.ToString();
            }
        }

        /// <summary>Reads a JSON object. Texts that look like dates stay texts.</summary>
        private static JObject Read(string json)
        {
            using (var reader = new JsonTextReader(new StringReader(json ?? "")) { DateParseHandling = DateParseHandling.None })
                return JObject.Load(reader);
        }

        // ---- the module side ----

        /// <summary>
        /// Publishes a source for the chat. A source with the same identifier is replaced only if it comes from the same assembly (the module was reloaded).
        /// false: the identifier belongs to a module of another assembly, nothing changed.
        /// </summary>
        public static bool Publish(IChatToolSource source)
        {
            if (source == null)
                throw new ArgumentNullException(nameof(source));
            var id = source.Id;
            if (!IsValidId(id))
                throw new ArgumentException("The source identifier “" + id + "” is invalid: lowercase Latin letters, digits and \"-\", starting with a letter, 2–20 characters.", nameof(source));
            if (string.IsNullOrWhiteSpace(source.Title))
                throw new ArgumentException("The source “" + id + "” has no title (Title).", nameof(source));
            var table = Table(true);
            lock (table)
            {
                if (table.TryGetValue(id, out var current) && !SamePublisher(PublisherOf(current), NameOf(source.GetType().Assembly)))
                    return false;
                table[id] = new ModuleSide(source).HandleAsync;
                return true;
            }
        }

        /// <summary>Withdraws the publication. false: there was no such source, or it belongs to a module of another assembly.</summary>
        public static bool Unpublish(string id)
        {
            var table = Table(false);
            if (table == null || id == null)
                return false;
            lock (table)
            {
                if (!table.TryGetValue(id, out var current))
                    return false;
                // There is no source to compare with, so the copy of the contract decides: this one, or an earlier copy in the same assembly (it was loaded again).
                if (!SamePublisher(ContractOf(current), NameOf(typeof(SharedToolSources).Assembly)))
                    return false;
                return table.TryRemove(id, out var removed);
            }
        }

        /// <summary>
        /// The name of the assembly a handler comes from; null if it has none (generated code). It protects from mistakes, for example two modules with one
        /// identifier, not from a module that wants to deceive: everything here runs with the rights of the application.
        /// </summary>
        internal static string PublisherOf(Func<string, CancellationToken, Task<string>> handler)
        {
            // The contract may be compiled into a library that several assemblies of a module share, so the source itself is asked. In another copy
            // of the contract ModuleSide is another type, hence the name; a handler of an older copy does not have it.
            var source = handler.Target?.GetType().GetProperty(nameof(ModuleSide.SourceAssembly))?.GetValue(handler.Target, null) as System.Reflection.Assembly;
            return source == null ? ContractOf(handler) : NameOf(source);
        }

        /// <summary>The name of the assembly that holds the copy of the contract the handler was made by.</summary>
        private static string ContractOf(Func<string, CancellationToken, Task<string>> handler)
        {
            var type = handler.Method.DeclaringType;
            return type == null ? null : NameOf(type.Assembly);
        }

        private static string NameOf(System.Reflection.Assembly assembly) => assembly.IsDynamic ? null : assembly.GetName().Name;

        private static bool SamePublisher(string one, string other) => one == null || other == null || string.Equals(one, other, StringComparison.OrdinalIgnoreCase);

        private sealed class ModuleSide
        {
            private sealed class Tool
            {
                public string Name;
                public string Description;
                public JObject Schema;
                public bool Write;
                public Func<JObject, CancellationToken, Task<ConfirmationRequest>> Confirm;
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
                    Func<JObject, CancellationToken, Task<ConfirmationRequest>> later = null;
                    if (confirm != null)
                        later = (args, ct) => Task.FromResult(confirm(args));
                    return Write(name, description, schema, later, run);
                }

                public IChatToolBuilder Write(string name, string description, JObject schema, Func<JObject, CancellationToken, Task<ConfirmationRequest>> confirm, Func<JObject, CancellationToken, Task<object>> run)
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

            /// <summary>Read by name from other copies of the contract (<see cref="PublisherOf"/>): do not rename.</summary>
            public System.Reflection.Assembly SourceAssembly => _source.GetType().Assembly;

            public async Task<string> HandleAsync(string request, CancellationToken cancellation)
            {
                JObject message;
                try
                {
                    message = Read(request);
                }
                catch (JsonException)
                {
                    return Text(new JObject { ["exception"] = "BadRequest", ["message"] = "The request is not JSON." });
                }

                try
                {
                    HostCalls.Token = (string)message["host"]; // it is gone again when this method returns: the value belongs to the asynchronous flow
                    switch ((string)message["op"])
                    {
                        case "describe":
                            return Text(new JObject
                            {
                                ["protocol"] = 1,
                                ["id"] = _source.Id,
                                ["title"] = _source.Title,
                                ["description"] = _source.Description,
                            });
                        case "tools":
                            return Describe();
                        case "confirm":
                            return await ConfirmAsync(message, cancellation).ConfigureAwait(false);
                        case "call":
                            return await CallAsync(message, cancellation).ConfigureAwait(false);
                        default:
                            return Text(new JObject { ["exception"] = "BadRequest", ["message"] = "Unknown request: " + (string)message["op"] });
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception caught)
                {
                    // A module that waits with Result or Wait gets the reason wrapped.
                    var ex = caught;
                    while (ex is AggregateException && ex.InnerException != null)
                        ex = ex.InnerException;
                    if (ex is OperationCanceledException)
                        throw new OperationCanceledException(ex.Message, ex);
                    if (IsToolFailure(ex, out var declined))
                        return Text(new JObject { ["failure"] = ex.Message, ["declined"] = declined });
                    var text = (ex.Message ?? "").Replace("\r", " ").Replace("\n", " ");
                    return Text(new JObject { ["exception"] = ex.GetType().Name, ["message"] = text.Length <= MaxMessageChars ? text : text.Substring(0, MaxMessageChars) + "…" });
                }
            }

            /// <summary>The chat has a <see cref="ToolFailure"/> of its own, compiled into its assembly; an error of a host call arrives as that type.</summary>
            private static bool IsToolFailure(Exception ex, out bool declined)
            {
                declined = false;
                if (ex is ToolFailure own)
                {
                    declined = own.Declined;
                    return true;
                }
                if (ex.GetType().FullName != typeof(ToolFailure).FullName)
                    return false;
                declined = ex.GetType().GetProperty(nameof(ToolFailure.Declined))?.GetValue(ex, null) as bool? == true;
                return true;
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
                        throw new ArgumentException("The tool “" + tool.Name + "” is declared twice.");
                }
                lock (_gate)
                    _tools = tools;
                return Text(new JObject
                {
                    ["tools"] = new JArray(capture.Tools.Select(t => new JObject
                    {
                        ["name"] = t.Name,
                        ["description"] = t.Description,
                        ["schema"] = t.Schema,
                        ["write"] = t.Write,
                    })),
                });
            }

            private Tool Find(JObject message)
            {
                var name = (string)message["tool"];
                lock (_gate)
                {
                    if (name != null && _tools.TryGetValue(name, out var known))
                        return known;
                }
                // The module was restarted or the set has not been requested yet: declare again.
                Describe();
                lock (_gate)
                {
                    if (name != null && _tools.TryGetValue(name, out var found))
                        return found;
                }
                throw new ToolFailure("The module has no tool “" + name + "”.");
            }

            private async Task<string> ConfirmAsync(JObject message, CancellationToken cancellation)
            {
                var tool = Find(message);
                var request = !tool.Write || tool.Confirm == null
                    ? null
                    : await tool.Confirm(message["arguments"] as JObject ?? new JObject(), cancellation).ConfigureAwait(false);
                if (request == null)
                    return Text(new JObject { ["none"] = true });
                return Text(new JObject { ["title"] = request.Title, ["lines"] = new JArray(request.Lines ?? new string[0]), ["always"] = request.AlwaysAsk });
            }

            private async Task<string> CallAsync(JObject message, CancellationToken cancellation)
            {
                var tool = Find(message);
                var result = await tool.Run(message["arguments"] as JObject ?? new JObject(), cancellation).ConfigureAwait(false);
                if (result == null || result is string)
                    return Text(new JObject { ["text"] = (string)result ?? "" });
                // The value goes in as it was serialized: parsing it again could change dates and numbers.
                return "{\"json\":" + JsonConvert.SerializeObject(result, ResultSettings) + "}";
            }
        }

        // ---- the chat side ----

        /// <summary>A published source as the chat sees it: usable, or with the reason why it is not.</summary>
        internal sealed class Published
        {
            public string Id;

            /// <summary>The assembly that published it, null if unknown (<see cref="PublisherOf"/>).</summary>
            public string Publisher;

            /// <summary>null if the source cannot be used.</summary>
            public IChatToolSource Source;
            public string Failure;
        }

        /// <summary>Whether any module has published a source. Asks nobody.</summary>
        internal static bool Any => Table(false)?.IsEmpty == false;

        /// <summary>The sources published by the application's modules: one per identifier, in identifier order. An unavailable source is skipped.</summary>
        public static IReadOnlyList<IChatToolSource> Discover() => DiscoverAll().Where(p => p.Source != null).Select(p => p.Source).ToList();

        /// <summary>
        /// All published sources, also those that do not work. New ones are asked for their description, all at the same time: the wait is no longer than
        /// <see cref="SetupTimeout"/>, but it does not belong on the UI thread.
        /// </summary>
        internal static IReadOnlyList<Published> DiscoverAll()
        {
            var table = Table(false);
            if (table == null)
                return new Published[0];
            var asked = table.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => Bridge(p.Key, p.Value)).ToArray();
            return Task.WhenAll(asked).GetAwaiter().GetResult();
        }

        private static Task<Published> Bridge(string id, Func<string, CancellationToken, Task<string>> handler)
        {
            lock (Bridges)
            {
                if (Bridges.TryGetValue(handler, out var entry))
                {
                    if (!entry.Answer.IsCompleted || entry.Answer.Result.Source != null || DateTime.UtcNow - entry.AnsweredAt < RetryAfterFailure)
                        return entry.Answer;
                    Bridges.Remove(handler);
                }
                var created = new Entry();
                created.Answer = Task.Run(async () =>
                {
                    var answer = await Bridged.CreateAsync(id, handler).ConfigureAwait(false);
                    created.AnsweredAt = DateTime.UtcNow;
                    return answer;
                });
                Bridges.Add(handler, created);
                return created.Answer;
            }
        }

        private sealed class Entry
        {
            public Task<Published> Answer;
            public DateTime AnsweredAt;
        }

        // One intermediary per handler: the description is requested once until the module replaces the handler; a failure is remembered for RetryAfterFailure.
        private static readonly ConditionalWeakTable<Func<string, CancellationToken, Task<string>>, Entry> Bridges =
            new ConditionalWeakTable<Func<string, CancellationToken, Task<string>>, Entry>();

        private sealed class Bridged : IChatToolSource
        {
            private readonly Func<string, CancellationToken, Task<string>> _handler;
            private volatile Tuple<DateTime, string> _silence; // when the module last left the question about its tools without an answer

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

            public static async Task<Published> CreateAsync(string id, Func<string, CancellationToken, Task<string>> handler)
            {
                var result = new Published { Id = id };
                try
                {
                    result.Publisher = PublisherOf(handler);
                    if (!IsValidId(id))
                        throw new InvalidOperationException("The source identifier is invalid.");
                    var info = await new Bridged(id, id, null, handler).AskAsync("describe").ConfigureAwait(false);
                    var title = (string)info["title"];
                    if (string.IsNullOrWhiteSpace(title))
                        throw new InvalidOperationException("The source has no title.");
                    result.Source = new Bridged(id, title.Trim(), (string)info["description"], handler);
                }
                catch (Exception ex)
                {
                    result.Failure = string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message;
                }
                return result;
            }

            public void DescribeTools(IChatToolBuilder tools)
            {
                // Every conversation asks: a module that hangs must not cost the wait, and one more blocked thread, each time.
                var silence = _silence;
                if (silence != null && DateTime.UtcNow - silence.Item1 < RetryAfterFailure)
                    throw new TimeoutException(silence.Item2);
                JObject response;
                try
                {
                    response = AskAsync("tools").GetAwaiter().GetResult();
                    _silence = null;
                }
                catch (TimeoutException ex)
                {
                    _silence = Tuple.Create(DateTime.UtcNow, ex.Message);
                    throw;
                }
                foreach (var token in response["tools"] as JArray ?? new JArray())
                {
                    var tool = (JObject)token;
                    var name = (string)tool["name"];
                    var description = (string)tool["description"];
                    var schema = tool["schema"] as JObject;
                    if ((bool?)tool["write"] == true)
                        tools.Write(name, description, schema, (args, ct) => ConfirmAsync(name, args, ct), (args, ct) => CallAsync(name, args, ct));
                    else
                        tools.Read(name, description, schema, (args, ct) => CallAsync(name, args, ct));
                }
            }

            private async Task<ConfirmationRequest> ConfirmAsync(string tool, JObject args, CancellationToken cancellation)
            {
                var response = Parse(await _handler(Request("confirm", tool, args), cancellation).ConfigureAwait(false));
                if ((bool?)response["none"] == true)
                    return null;
                return new ConfirmationRequest
                {
                    Title = (string)response["title"],
                    Lines = (response["lines"] as JArray ?? new JArray()).Select(l => (string)l).ToArray(),
                    AlwaysAsk = (bool?)response["always"] == true,
                };
            }

            private async Task<object> CallAsync(string tool, JObject args, CancellationToken cancellation)
            {
                var response = Parse(await _handler(Request("call", tool, args), cancellation).ConfigureAwait(false));
                if (response["text"] != null)
                    return (string)response["text"];
                return response["json"] == null ? "" : Text(response["json"]);
            }

            private static string Request(string operation, string tool, JObject args)
            {
                var request = new JObject { ["op"] = operation, ["tool"] = tool, ["arguments"] = args };
                if (HostCalls.Token != null)
                    request["host"] = HostCalls.Token;
                return Text(request);
            }

            /// <summary>Service requests are short: the module answers them without the application's UI thread and within <see cref="SetupTimeout"/>.</summary>
            private async Task<JObject> AskAsync(string operation)
            {
                var limit = SetupTimeout;
                using (var stop = new CancellationTokenSource())
                {
                    var task = Task.Run(() => _handler(Text(new JObject { ["op"] = operation }), stop.Token));
                    if (await Task.WhenAny(task, Task.Delay(limit, stop.Token)).ConfigureAwait(false) != task)
                    {
                        stop.Cancel();
                        var ignored = task.ContinueWith(t => t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                        throw new TimeoutException("The module did not answer within " + (int)limit.TotalSeconds + " s.");
                    }
                    stop.Cancel();
                    return Parse(await task.ConfigureAwait(false));
                }
            }

            private static JObject Parse(string raw)
            {
                JObject response;
                try
                {
                    response = Read(raw);
                }
                catch (JsonException)
                {
                    throw new InvalidOperationException("The module did not answer with JSON.");
                }
                if (response["failure"] != null)
                    throw new ToolFailure((string)response["failure"], (bool?)response["declined"] == true);
                if (response["exception"] != null)
                    throw new InvalidOperationException((string)response["exception"] + ": " + (string)response["message"]);
                return response;
            }
        }
    }

    /// <summary>
    /// Lets a tool do its work where the application allows it, for example in a valid Revit API context, without an event handler of its own in every module.
    /// It works inside <c>confirm</c> and <c>run</c> of a tool, in chats that offer it. The chat decides which thread it is, in what order the calls go
    /// and what surrounds them (undo, checks); what <c>state</c> holds is described by the application's chat.
    /// <code>
    /// .Read("count", "Number of walls", schema, (args, ct) => HostCalls.RunAsync(state => Count(state), ct))
    /// </code>
    /// The link is again only mscorlib types: the chat puts an executor for one call into the application domain's data under a random token and names the token in the request.
    /// </summary>
    public static class HostCalls
    {
        /// <summary>The key of the application domain data that holds the executors by token.</summary>
        public const string DomainKey = "NetIntelligentChat.HostCalls.v1";

        private static readonly AsyncLocal<string> Current = new AsyncLocal<string>();

        /// <summary>The token of the running call; null if the chat offers no host calls or no call is running.</summary>
        internal static string Token
        {
            get => Current.Value;
            set => Current.Value = value;
        }

        /// <summary>Whether <see cref="RunAsync"/> can be used here: a tool is being called and the chat offers host calls.</summary>
        public static bool Available => Token != null;

        /// <summary>
        /// Runs <paramref name="action"/> in the application's context and returns its result. An exception of the action comes out of the task unchanged.
        /// If the call is stopped while the action waits for its turn, the action does not run; once it runs, it is not interrupted.
        /// </summary>
        /// <param name="options">What the application's chat understands beyond the default, in its own format; null: nothing special.</param>
        /// <exception cref="ToolFailure">The chat offers no host calls, or the call the work belongs to has ended.</exception>
        public static Task<object> RunAsync(Func<object, object> action, CancellationToken cancellation, string options = null)
        {
            if (action == null)
                throw new ArgumentNullException(nameof(action));
            var token = Token;
            if (token == null)
                throw new ToolFailure("The chat does not let modules work in the application's context here. The installed chat may be too old: update it.");
            var table = Table(false);
            if (table == null || !table.TryGetValue(token, out var executor))
                throw new ToolFailure("The tool call this work belongs to has ended.");
            return executor(state =>
            {
                // The application runs the action on its own thread, where the token is not set: the action may make a host call too.
                var previous = Token;
                Token = token;
                try
                {
                    return action(state);
                }
                finally
                {
                    Token = previous;
                }
            }, options, cancellation);
        }

        /// <summary>The chat side: offers an executor for one call and returns its token.</summary>
        internal static string Offer(HostExecutor executor)
        {
            var token = Guid.NewGuid().ToString("N");
            Table(true)[token] = executor;
            return token;
        }

        /// <summary>The chat side: the call has ended.</summary>
        internal static void Withdraw(string token) => Table(false)?.TryRemove(token, out var removed);

        private static ConcurrentDictionary<string, HostExecutor> Table(bool create)
        {
            lock (AppDomain.CurrentDomain)
            {
                var table = AppDomain.CurrentDomain.GetData(DomainKey) as ConcurrentDictionary<string, HostExecutor>;
                if (table == null && create)
                {
                    table = new ConcurrentDictionary<string, HostExecutor>(StringComparer.Ordinal);
                    AppDomain.CurrentDomain.SetData(DomainKey, table);
                }
                return table;
            }
        }
    }
}
