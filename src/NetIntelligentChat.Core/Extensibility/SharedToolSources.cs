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
    /// The link between the application's modules and the chat without a shared assembly. The application's modules (client plugins) are loaded in name order and cannot reference
    /// the types of an assembly that is not loaded yet: a shared contract assembly breaks the loading of a module if the chat comes later. So the link goes
    /// through a shared dictionary of the application domain that holds only mscorlib types: the source identifier and a handler
    /// <c>Func&lt;string, CancellationToken, Task&lt;string&gt;&gt;</c> that takes a JSON request and answers with JSON. Whoever loads first, the registration
    /// is not lost; without a chat the dictionary just lies there with no reader.
    /// <para>
    /// The sources of this file are the same in the module (it compiles them into its own assembly from the contract package) and in the chat. The protocol: requests
    /// <c>describe</c> (identifier, title, description), <c>tools</c> (tool descriptions), <c>confirm</c> (the card text for a write
    /// tool), <c>call</c> (a call). The protocol version is in the key name: a new version gets a new key, old modules keep working.
    /// </para>
    /// </summary>
    public static class SharedToolSources
    {
        /// <summary>The key of the application domain data (<see cref="AppDomain.GetData"/>). The protocol version is part of the name.</summary>
        public const string DomainKey = "NetIntelligentChat.ToolSources.v1";

        /// <summary>How long the chat waits for an answer to service requests (description, tools, card text); a tool call is limited by <c>SourceTools</c>.</summary>
        public static TimeSpan SetupTimeout { get; set; } = TimeSpan.FromSeconds(10);

        /// <summary>How long the chat does not repeat the description of a source that did not answer or answered garbage (the settings window must not hang at every opening).</summary>
        public static TimeSpan RetryAfterFailure { get; set; } = TimeSpan.FromSeconds(60);

        private const int MaxMessageChars = 300;
        private static readonly Regex IdPattern = new Regex("^[a-z][a-z0-9-]{1,19}$", RegexOptions.Compiled);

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

        // ---- the module side ----

        /// <summary>Publishes a source for the chat (replacing a source with the same identifier).</summary>
        public static void Publish(IChatToolSource source)
        {
            if (source == null)
                throw new ArgumentNullException(nameof(source));
            var id = source.Id;
            if (!IsValidId(id))
                throw new ArgumentException("The source identifier “" + id + "” is invalid: lowercase Latin letters, digits and \"-\", starting with a letter, 2–20 characters.", nameof(source));
            if (string.IsNullOrWhiteSpace(source.Title))
                throw new ArgumentException("The source “" + id + "” has no title (Title).", nameof(source));
            Table(true)[id] = new ModuleSide(source).HandleAsync;
        }

        /// <summary>Withdraws the publication. false: there was no such source.</summary>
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
                    return new JObject { ["exception"] = "BadRequest", ["message"] = "The request is not JSON." }.ToString(Formatting.None);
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
                            return new JObject { ["exception"] = "BadRequest", ["message"] = "Unknown request: " + (string)message["op"] }.ToString(Formatting.None);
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
                        throw new ArgumentException("The tool “" + tool.Name + "” is declared twice.");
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
                // The module was restarted or the set has not been requested yet: declare again.
                Describe();
                lock (_gate)
                {
                    if (name != null && _tools.TryGetValue(name, out var found))
                        return found;
                }
                throw new ToolFailure("The module has no tool “" + name + "”.");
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

        // ---- the chat side ----

        /// <summary>The sources published by the application's modules: one per identifier, in identifier order. An unavailable source is skipped.</summary>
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

        // One intermediary per handler: the description is requested once until the module replaces the handler; a failure is remembered for RetryAfterFailure.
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

            // Service requests are short and do not touch the UI thread: wait for them from any thread, no longer than SetupTimeout.
            private JObject Ask(JObject request)
            {
                var task = Task.Run(() => _handler(request.ToString(Formatting.None), CancellationToken.None));
                if (!task.Wait(SetupTimeout))
                    throw new TimeoutException("The module did not answer within " + (int)SetupTimeout.TotalSeconds + " s.");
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
}
