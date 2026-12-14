using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Agent;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.Extensions;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Settings;
using NetIntelligentChat.Core.Tools;

namespace NetIntelligentChat.KnowledgeLive
{
    /// <summary>
    /// KnowledgeLive --cases cases.json --base-url https://api.example/v1 --model name --api-key-env NAME --out dir
    ///               [--ezrag http://localhost:8765 --ezrag-key-env EZRAG_KEY] [--conditions baseline,rag-ref] [--only K01,P02] [--repeat 1] [--jobs 1] [--force]
    ///
    /// Runs the behaviour tests of the EzRag repository (tests/behavior/cases.json) with the chat's own engine: the built-in agent, the extension client and
    /// "Add a knowledge base" (KnowledgeBaseSetup) are the code the chat window uses. The company's application tools of the tests are stand-ins in this process that
    /// only record what the model asked for. One transcript per run, <c>{case}__{condition}__{repeat}.json</c>, in the schema of scripts/behavior_eval.py of EzRag:
    /// <c>python scripts/behavior_eval.py report &lt;out dir&gt;</c> scores it and puts it in the same table as the runs of the Python runner.
    /// A condition named baseline runs without the knowledge base, every other name runs with it (the name is only a label of how the library was indexed);
    /// a name that ends with -plain (rag-ref-plain) runs with the prompt of the case alone, without the chat's own wording around it.
    /// </summary>
    internal static class Program
    {
        private static int Main(string[] args)
        {
            try
            {
                return Run(Options.Parse(args)).GetAwaiter().GetResult();
            }
            catch (UsageException ex)
            {
                Console.Error.WriteLine(ex.Message);
                return 2;
            }
        }

        private static async Task<int> Run(Options options)
        {
            var casesPath = options.Require("--cases");
            var baseUrl = options.Require("--base-url");
            var model = options.Require("--model");
            var outDir = options.Require("--out");
            var apiKeyEnv = options.Get("--api-key-env");
            var apiKey = string.IsNullOrEmpty(apiKeyEnv) ? "" : Environment.GetEnvironmentVariable(apiKeyEnv) ?? "";
            if (!string.IsNullOrEmpty(apiKeyEnv) && apiKey.Length == 0)
                throw new UsageException("The environment variable " + apiKeyEnv + " is empty.");
            var conditions = options.Get("--conditions", "baseline,rag-ref").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).ToList();
            var only = options.Get("--only", "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(s => s.Trim()).ToList();
            var repeat = Math.Max(1, options.GetInt("--repeat", 1));
            var jobs = Math.Max(1, options.GetInt("--jobs", 1));
            var force = options.Has("--force");

            var spec = JObject.Parse(File.ReadAllText(casesPath, Encoding.UTF8));
            var cases = ((JArray)spec["cases"]).OfType<JObject>().Where(c => only.Count == 0 || only.Contains((string)c["id"])).ToList();

            Uri library = null;
            string libraryKey = null;
            if (conditions.Any(c => c != "baseline"))
            {
                if (!KnowledgeBaseSetup.TryNormalizeAddress(options.Require("--ezrag"), out library, out var keyFromAddress, out var problem))
                    throw new UsageException(problem);
                var keyEnv = options.Get("--ezrag-key-env", "EZRAG_KEY");
                libraryKey = Environment.GetEnvironmentVariable(keyEnv);
                if (string.IsNullOrEmpty(libraryKey))
                    libraryKey = keyFromAddress;
                if (string.IsNullOrEmpty(libraryKey))
                    throw new UsageException("The key of the knowledge base is not set: put it into the environment variable " + keyEnv + " (it is never taken from the command line).");
            }

            Directory.CreateDirectory(outDir);
            var settings = new BuiltInAgentSettings
            {
                BaseUrl = baseUrl,
                ApiKey = apiKey,
                TimeoutSeconds = options.GetInt("--timeout", 180),
                MaxToolRounds = options.GetInt("--max-rounds", 15),
            };
            var context = new RunContext
            {
                Spec = spec,
                Settings = settings,
                Model = model,
                Library = library,
                LibraryKey = libraryKey,
                PromptStyle = options.Get("--prompt", "nic"),
                RunTimeout = TimeSpan.FromSeconds(options.GetInt("--run-timeout", 400)),
            };

            var queue = new List<Job>();
            foreach (var c in cases)
            {
                foreach (var condition in conditions)
                {
                    for (var rep = 0; rep < repeat; rep++)
                    {
                        var path = Path.Combine(outDir, (string)c["id"] + "__" + condition + "__" + rep + ".json");
                        if (File.Exists(path) && !force)
                            continue;
                        queue.Add(new Job { Case = c, Condition = condition, Repeat = rep, Path = path });
                    }
                }
            }
            Console.WriteLine("{0} runs to do with {1} in parallel, model {2}", queue.Count, jobs, model);

            var done = 0;
            var gate = new SemaphoreSlim(jobs);
            var work = queue.Select(async job =>
            {
                await gate.WaitAsync().ConfigureAwait(false);
                try
                {
                    var transcript = await RunOneAsync(context, job).ConfigureAwait(false);
                    File.WriteAllText(job.Path, transcript.ToString(Formatting.Indented), new UTF8Encoding(false));
                    var n = Interlocked.Increment(ref done);
                    Console.WriteLine("[{0}/{1}] {2} {3,-9} requests {4} library calls {5} actions {6}{7}", n, queue.Count, (string)job.Case["id"], job.Condition,
                        (int)transcript["requests"], ((JArray)transcript["calls"]).Count(c => (string)c["server"] == "ezrag"), ((JArray)transcript["actions"]).Count,
                        string.IsNullOrEmpty((string)transcript["error"]) ? "" : " ERROR " + Shorten((string)transcript["error"], 100));
                }
                finally
                {
                    gate.Release();
                }
            }).ToList();
            await Task.WhenAll(work).ConfigureAwait(false);
            Console.WriteLine("Transcripts are in {0}. Score them: python scripts/behavior_eval.py report {0}", outDir);
            return 0;
        }

        private static async Task<JObject> RunOneAsync(RunContext context, Job job)
        {
            var withLibrary = job.Condition != "baseline";
            var actions = new ActionTools((JArray)context.Spec["tools"]);
            var recorder = new RecordingTools();
            var sink = new CollectingSink();
            var requests = 0;
            var promptTokens = 0;
            var completionTokens = 0;
            var log = new List<string>();
            var started = Stopwatch.StartNew();
            string error = "";
            string system = "";

            var handler = new HttpClientHandler { AllowAutoRedirect = false };
            using (var http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(10) })
            {
                McpExtensions extensions = null;
                var providers = new List<IMcpToolProvider> { actions };
                var owned = new List<IMcpToolProvider>();
                if (withLibrary)
                {
                    // The same entry the chat window makes for "Add a knowledge base".
                    var server = KnowledgeBaseSetup.Create(context.Library, context.LibraryKey);
                    server.Confirm = McpConfirm.ReadOnlyAuto;
                    extensions = new McpExtensions(new[] { server }, false,
                        McpExtensions.DefaultTransports(() => http, Path.GetTempPath(), Environment.GetEnvironmentVariable("PATH")),
                        new AutoApprove(), sink.Notice, (name, data) => log.Add(name));
                    providers.Add(extensions);
                    owned.Add(extensions);
                }
                var composite = new CompositeToolProvider(providers, owned);
                recorder.Inner = composite;

                var profile = new ChatProfile { AppName = "the Veltrane workspace", SystemPrompt = (string)context.Spec["system_prompt"] };
                // A condition whose name ends with -plain gets only the prompt of the case (no chat wording around it): the difference to the same
                // condition without the suffix is the effect of the chat's own prompt. The notes of the knowledge base server come in both.
                var plain = context.PromptStyle == "plain" || job.Condition.EndsWith("-plain", StringComparison.Ordinal);
                var prompt = plain
                    ? (string)context.Spec["system_prompt"]
                    : ChatPrompts.System(profile, null, new PromptCapabilities { Extensions = withLibrary });

                void ModelLog(string name, object data)
                {
                    if (name != "model-request" || data == null)
                        return;
                    var json = JObject.FromObject(data);
                    Interlocked.Increment(ref requests);
                    Interlocked.Add(ref promptTokens, (int?)json["promptTokens"] ?? 0);
                    Interlocked.Add(ref completionTokens, (int?)json["completionTokens"] ?? 0);
                }

                using (var agent = new BuiltInAgentConnection(http, context.Settings, context.Model, prompt, recorder, sink, ModelLog))
                using (var limit = new CancellationTokenSource(context.RunTimeout))
                {
                    try
                    {
                        await agent.StartAsync(limit.Token).ConfigureAwait(false);
                        var notes = recorder.PromptNotes();
                        system = prompt + (string.IsNullOrWhiteSpace(notes) ? "" : "\n\n" + notes.Trim()) + "\n\n" + BuiltInAgentConnection.ModeNote(recorder.ListTools());
                        if (withLibrary && !recorder.ListTools().Any(t => t.Name.StartsWith("ezrag_", StringComparison.Ordinal)))
                            error = "the knowledge base did not connect: " + string.Join(" | ", sink.Notices);
                        else
                            await agent.PromptAsync((string)job.Case["prompt"], limit.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        error = "the run took longer than " + (int)context.RunTimeout.TotalSeconds + " s";
                    }
                    catch (Exception ex)
                    {
                        error = ex.Message;
                    }
                }
            }

            if (string.IsNullOrEmpty(error) && sink.Errors.Count > 0)
                error = string.Join(" | ", sink.Errors);
            return new JObject
            {
                ["case"] = (string)job.Case["id"],
                ["condition"] = job.Condition,
                ["repeat"] = job.Repeat,
                ["driver"] = "nic",
                ["model"] = context.Model,
                ["prompt"] = (string)job.Case["prompt"],
                ["system"] = system,
                ["final"] = sink.Answer,
                ["actions"] = new JArray(actions.Calls.Select(c => new JObject { ["tool"] = c.Tool, ["args"] = c.Args })),
                ["calls"] = new JArray(recorder.Calls),
                ["notices"] = new JArray(sink.Notices),
                ["requests"] = requests,
                ["prompt_tokens"] = promptTokens,
                ["completion_tokens"] = completionTokens,
                ["seconds"] = Math.Round(started.Elapsed.TotalSeconds, 1),
                ["error"] = error,
            };
        }

        private static string Shorten(string text, int max) => text.Length <= max ? text : text.Substring(0, max) + "…";

        private sealed class RunContext
        {
            public JObject Spec;
            public BuiltInAgentSettings Settings;
            public string Model;
            public Uri Library;
            public string LibraryKey;
            public string PromptStyle;
            public TimeSpan RunTimeout;
        }

        private sealed class Job
        {
            public JObject Case;
            public string Condition;
            public int Repeat;
            public string Path;
        }
    }

    /// <summary>The company's application tools of the tests: they do nothing but record the call (that is what gets scored).</summary>
    internal sealed class ActionTools : IMcpToolProvider
    {
        private readonly Dictionary<string, string> _replies = new Dictionary<string, string>();
        private readonly HashSet<string> _notRecorded = new HashSet<string>();
        private readonly List<McpToolDefinition> _tools;
        private readonly object _gate = new object();

        public ActionTools(JArray tools)
        {
            _tools = tools.OfType<JObject>()
                .Select(t => new McpToolDefinition((string)t["name"], (string)t["description"], (JObject)t["parameters"], false))
                .ToList();
            // What a tool answers, and whether a call counts as an action, is part of the case (cases.json), the same in every harness.
            foreach (var t in tools.OfType<JObject>())
            {
                _replies[(string)t["name"]] = (string)t["reply"] ?? "Done.";
                if (t["record"] != null && !(bool)t["record"])
                    _notRecorded.Add((string)t["name"]);
            }
        }

        public List<ActionCall> Calls { get; } = new List<ActionCall>();

        public event EventHandler ToolsChanged
        {
            add { }
            remove { }
        }

        public IReadOnlyList<McpToolDefinition> ListTools() => _tools;

        public Task<McpToolResult> CallAsync(string name, JObject arguments, CancellationToken cancellation)
        {
            if (_tools.All(t => t.Name != name))
                return Task.FromResult(McpToolResult.Error("Unknown tool " + name + "."));
            if (!_notRecorded.Contains(name))
            {
                lock (_gate)
                    Calls.Add(new ActionCall { Tool = name, Args = (JObject)(arguments ?? new JObject()).DeepClone() });
            }
            return Task.FromResult(McpToolResult.Ok(_replies.TryGetValue(name, out var reply) ? reply : "Done."));
        }
    }

    internal sealed class ActionCall
    {
        public string Tool;
        public JObject Args;
    }

    /// <summary>Stands between the agent and the tool set: passes everything through and writes down each call with the answer the model got.</summary>
    internal sealed class RecordingTools : IToolSession, IToolDescriber, IPromptNoteSource
    {
        private const int KeepChars = 24000;
        private readonly object _gate = new object();

        public CompositeToolProvider Inner;
        public List<JObject> Calls { get; } = new List<JObject>();

        public event EventHandler ToolsChanged
        {
            add { }
            remove { }
        }

        public Task InitializeAsync(CancellationToken cancellation) => Inner.InitializeAsync(cancellation);

        public IReadOnlyList<McpToolDefinition> ListTools() => Inner.ListTools();

        public string Describe(string toolName, JObject arguments) => Inner.Describe(toolName, arguments);

        public string PromptNotes() => Inner.PromptNotes();

        public async Task<McpToolResult> CallAsync(string name, JObject arguments, CancellationToken cancellation)
        {
            var result = await Inner.CallAsync(name, arguments, cancellation).ConfigureAwait(false);
            var text = result.Text ?? "";
            var record = new JObject
            {
                ["tool"] = name,
                ["server"] = name.StartsWith("ezrag_", StringComparison.Ordinal) ? "ezrag" : "actions",
                ["args"] = arguments,
                ["ok"] = !result.IsError,
                ["result"] = text.Length <= KeepChars ? text : text.Substring(0, KeepChars),
                ["images"] = result.Images.Count,
                ["original"] = name.StartsWith("ezrag_", StringComparison.Ordinal) ? name.Substring("ezrag_".Length) : name,
            };
            lock (_gate)
                Calls.Add(record);
            return result;
        }

        public void Dispose() => Inner.Dispose();
    }

    internal sealed class AutoApprove : IConfirmationService
    {
        public Task<ConfirmationDecision> RequestAsync(ConfirmationRequest request, TimeSpan timeout, CancellationToken cancellation) =>
            Task.FromResult(ConfirmationDecision.Approved);
    }

    internal sealed class CollectingSink : IChatSink
    {
        private readonly StringBuilder _answer = new StringBuilder();
        private readonly object _gate = new object();

        public List<string> Notices { get; } = new List<string>();
        public List<string> Errors { get; } = new List<string>();

        public string Answer
        {
            get
            {
                lock (_gate)
                    return _answer.ToString();
            }
        }

        public void StateChanged(ChatState state, string detail)
        {
        }

        public void AssistantText(string chunk)
        {
            lock (_gate)
                _answer.Append(chunk);
        }

        public void AssistantThought(string chunk)
        {
        }

        public void ToolActivity(string id, string title, string status)
        {
        }

        public void TurnFinished(string stopReason)
        {
        }

        public void Error(string message)
        {
            lock (_gate)
                Errors.Add(message);
        }

        public void Notice(string message)
        {
            lock (_gate)
                Notices.Add(message);
        }

        public Task<string> AskPermissionAsync(AcpPermissionRequest request, CancellationToken cancellation) => Task.FromResult<string>(null);
    }

    internal sealed class UsageException : Exception
    {
        public UsageException(string message) : base(message)
        {
        }
    }

    internal sealed class Options
    {
        private static readonly HashSet<string> Flags = new HashSet<string> { "--force" };
        private readonly Dictionary<string, string> _values = new Dictionary<string, string>(StringComparer.Ordinal);

        public static Options Parse(string[] args)
        {
            var result = new Options();
            for (var i = 0; i < args.Length; i++)
            {
                if (!args[i].StartsWith("--", StringComparison.Ordinal))
                    throw new UsageException("Unexpected argument " + args[i]);
                if (Flags.Contains(args[i]))
                    result._values[args[i]] = "1";
                else if (i + 1 < args.Length)
                    result._values[args[i]] = args[++i];
                else
                    throw new UsageException("The option " + args[i] + " needs a value.");
            }
            return result;
        }

        public bool Has(string name) => _values.ContainsKey(name);

        public string Get(string name, string fallback = null) => _values.TryGetValue(name, out var value) ? value : fallback;

        public int GetInt(string name, int fallback) => int.TryParse(Get(name), out var value) ? value : fallback;

        public string Require(string name) => Get(name) ?? throw new UsageException("The option " + name + " is required. See the comment at the top of Program.cs.");
    }
}
