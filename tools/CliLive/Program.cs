using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Acp;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.Claude;
using NetIntelligentChat.Core.Extensions;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Rpc;
using NetIntelligentChat.Core.Settings;
using NetIntelligentChat.Core.Tools;

namespace NetIntelligentChat.CliLive
{
    /// <summary>
    /// CliLive list | probe &lt;id&gt; [--handshake: no test message] | chat &lt;id&gt; "prompt" | mcp stdio|http ....
    /// Options: --path exe, --runner (allow npx), --args "text", --env NAME=VALUE (repeat), --data dir, --timeout seconds,
    /// --bridge nic-bridge.exe (gives the engine the application tool set), --model id, --allow (answer permission requests with allow once),
    /// --code-mode (the tools behind search and execute), --decline (the user refuses every change),
    /// --image file (attached to the first message), --cancel-after seconds (stops the first turn; chat takes several prompts, each is a turn).
    /// </summary>
    internal static class Program
    {
        private static int Main(string[] args)
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            if (args.Length == 0)
            {
                Console.WriteLine("CliLive list | install <id> [--yes] | signin <id> [--run] | probe <id|all> [--handshake] | chat <id> \"prompt\" [\"next prompt\"...]  [--path exe] [--runner] [--args \"..\"] [--env N=V] [--data dir] [--timeout s] [--bridge exe] [--model id] [--allow] [--code-mode] [--decline] [--image file] [--cancel-after s]");
                return 1;
            }

            var options = Options.Parse(args.Skip(1).ToArray());
            var dataRoot = options.Get("--data") ?? Path.Combine(Path.GetTempPath(), "clilive-data");
            Directory.CreateDirectory(dataRoot);
            var paths = new ChatPaths(dataRoot);
            Directory.CreateDirectory(paths.Workspace);
            CliCatalog.Reload(paths);
            foreach (var problem in CliCatalog.Problems)
                Console.WriteLine("engines.json: " + problem);

            switch (args[0])
            {
                case "list":
                    return List(options, paths);
                case "probe":
                    return Probe(options, paths).GetAwaiter().GetResult();
                case "chat":
                    return Chat(options, paths).GetAwaiter().GetResult();
                case "mcp":
                    return Mcp(options, paths).GetAwaiter().GetResult();
                case "install":
                    return Install(options, paths).GetAwaiter().GetResult();
                case "signin":
                    return SignIn(options, paths).GetAwaiter().GetResult();
                default:
                    Console.WriteLine("Unknown command " + args[0]);
                    return 1;
            }
        }

        private static EngineBuildContext Context(Options options, ChatSettings settings, ChatPaths paths, string bridge)
        {
            var environment = Environment.GetEnvironmentVariables().Cast<DictionaryEntry>()
                .GroupBy(e => (string)e.Key, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => (string)g.First().Value, StringComparer.OrdinalIgnoreCase);
            return new EngineBuildContext
            {
                Settings = settings,
                Paths = paths,
                Profile = new ChatProfile(),
                BridgePath = bridge,
                HostEnvironment = environment,
                PathVariable = string.Join(Path.PathSeparator.ToString(), new[] { EngineInstaller.PrefixOf(paths), Path.Combine(EngineInstaller.PrefixOf(paths), "bin"), EngineInstaller.ProgramsOf(paths), Environment.GetEnvironmentVariable("PATH") }.Where(d => !string.IsNullOrEmpty(d))), // the Install prefix first, as in the chat
                ExtraDirectories = EngineLocator.WellKnownDirectories(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData))
                    .Concat(new[] { EngineInstaller.PrefixOf(paths), Path.Combine(EngineInstaller.PrefixOf(paths), "bin"), EngineInstaller.ProgramsOf(paths) })
                    .ToArray(),
                Catalog = CliCatalog.Current,
            };
        }

        private static ChatSettings Settings(Options options, string id)
        {
            var settings = new ChatSettings
            {
                EngineId = id,
                ExecutablePath = options.Get("--path"),
                ExtraArguments = options.Get("--args"),
                ModelId = options.Get("--model"),
                AllowPackageRunners = options.Has("--runner"),
            };
            foreach (var pair in options.GetAll("--env"))
            {
                var at = pair.IndexOf('=');
                if (at > 0)
                    settings.Environment.Add(new EnvVarSetting { Name = pair.Substring(0, at), Value = pair.Substring(at + 1), Secret = true });
            }
            return settings;
        }

        private static int List(Options options, ChatPaths paths)
        {
            foreach (var cli in CliCatalog.Current)
            {
                var settings = Settings(options, cli.Id);
                var context = Context(options, settings, paths, null);
                var found = CliLauncher.Resolve(cli, settings, context.PathVariable, context.ExtraDirectories);
                Console.WriteLine("{0,-9} {1,-14} {2}", cli.Id, found.Availability, found.Message);
            }
            return 0;
        }

        private static async Task<int> Probe(Options options, ChatPaths paths)
        {
            var ids = options.Positional.Count > 0 && options.Positional[0] != "all"
                ? options.Positional.ToArray()
                : CliCatalog.Current.Select(c => c.Id).ToArray();
            var timeout = TimeSpan.FromSeconds(options.GetInt("--timeout", (int)EngineProbe.DefaultTimeout.TotalSeconds));
            var message = options.Has("--handshake") ? null : EngineProbe.DefaultTestMessage; // like the settings window: the test message proves the program answers
            var failed = 0;
            foreach (var id in ids)
            {
                var settings = Settings(options, id);
                EngineLaunch launch;
                try
                {
                    launch = EngineProfiles.Build(Context(options, settings, paths, null));
                }
                catch (EngineConfigurationException ex)
                {
                    Console.WriteLine("{0,-9} NOT STARTED  {1}", id, First(ex.Message));
                    failed++;
                    continue;
                }

                var watch = System.Diagnostics.Stopwatch.StartNew();
                var result = await EngineProbe.RunAsync(launch, launch.WorkingDirectory, timeout, CancellationToken.None, message).ConfigureAwait(false);
                Console.WriteLine("{0,-9} {1,-15} {2:n1}s  {3}", id, result.Status, watch.Elapsed.TotalSeconds, First(result.Message));
                Console.WriteLine("          start: {0} {1}", launch.FileName, string.Join(" ", launch.Arguments));
                if (launch.NodeBased)
                    Console.WriteLine("          node: {0}={1}", NodeTrust.SystemCaVariable, launch.Environment != null && launch.Environment.TryGetValue(NodeTrust.SystemCaVariable, out var system) ? system : "(inherited)");
                if (!string.IsNullOrEmpty(result.Warning))
                    Console.WriteLine("          WARNING: " + result.Warning);
                if (result.AuthMethods.Length > 0)
                    Console.WriteLine("          sign-in: " + string.Join(", ", result.AuthMethods.Select(m => m.Id + "/" + m.Type + (m.Args.Length > 0 ? " args=" + string.Join(" ", m.Args) : ""))));
                if (result.Models.Length > 0)
                    Console.WriteLine("          models: {0} (current {1})", result.Models.Length, result.CurrentModelId);
                if (result.Status == EngineProbeStatus.Failed)
                    failed++;
            }
            return failed == 0 ? 0 : 2;
        }

        private static async Task<int> Chat(Options options, ChatPaths paths)
        {
            if (options.Positional.Count < 2)
            {
                Console.WriteLine("chat <id> \"prompt\"");
                return 1;
            }
            var id = options.Positional[0];
            var settings = Settings(options, id);
            var bridge = options.Get("--bridge");
            var launch = EngineProfiles.Build(Context(options, settings, paths, bridge));
            Console.WriteLine("start: {0} {1}", launch.FileName, string.Join(" ", launch.Arguments));

            var secrets = new SessionSecrets();
            var pipeName = "clilive-" + Guid.NewGuid().ToString("N");
            var demo = new DemoTools(options.Has("--decline"));
            var tools = options.Has("--code-mode") ? demo.UseCodeMode() : (IMcpToolProvider)demo;
            var server = new McpServer(tools, "app", "1.0", "Tools of the CliLive harness.");
            using (var stop = new CancellationTokenSource())
            {
                if (!string.IsNullOrEmpty(bridge))
                    StartPipe(pipeName, server, tools, secrets, stop.Token);

                var sink = new ConsoleSink(options.Has("--allow"));
                var connectionOptions = new AcpConnectionOptions
                {
                    BridgePath = bridge,
                    PipeName = pipeName,
                    Secrets = secrets,
                    ModelId = settings.ModelId,
                    WorkingDirectory = paths.Workspace,
                    AskAgentPermissions = true,
                    ToolServerName = "app",
                    ReadTools = tools.ListTools().Where(t => t.ReadOnly).Select(t => t.Name).ToArray(),
                    DescribeTool = (name, arguments) => (tools as IToolDescriber)?.Describe(name, arguments),
                    TakeDeclined = server.TakeDeclined,
                };
                void Log(string kind, object data) => Console.WriteLine("  [log] {0} {1}", kind, data == null ? "" : JsonConvert.SerializeObject(data));
                var connection = launch.Protocol == EngineProtocol.ClaudeStream
                    ? (IAttachmentAgent)new ClaudeAgentConnection(launch, connectionOptions, sink, Log)
                    : new AcpAgentConnection(launch, connectionOptions, sink, Log);
                using (connection)
                using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(options.GetInt("--timeout", 180))))
                {
                    try
                    {
                        await connection.StartAsync(limit.Token).ConfigureAwait(false);
                        Console.WriteLine("session started: " + connection.DisplayName);
                        var first = true;
                        foreach (var text in options.Positional.Skip(1))
                        {
                            Console.WriteLine("sending: " + text);
                            var image = first ? options.Get("--image") : null;
                            var prompt = image == null ? new ChatPrompt(text) : new ChatPrompt(text, new[] { new ChatAttachment(Path.GetFileName(image), "", new ToolImage("image/png", File.ReadAllBytes(image))) });
                            var cancelAfter = first && options.Get("--cancel-after") != null ? options.GetInt("--cancel-after", 1) * 1000 : Timeout.Infinite;
                            using (new Timer(_ => connection.Cancel(), null, cancelAfter, Timeout.Infinite)) // the Stop button
                            {
                                var watch = System.Diagnostics.Stopwatch.StartNew();
                                var reason = await connection.SendPromptAsync(prompt, limit.Token).ConfigureAwait(false);
                                Console.WriteLine();
                                Console.WriteLine("stop reason: {0} ({1:n1}s)", reason, watch.Elapsed.TotalSeconds);
                            }
                            first = false;
                        }
                        Console.WriteLine("answer chars: " + sink.Answer.Length + ", tool calls on the app side: " + demo.Calls);
                        return sink.Answer.Length > 0 ? 0 : 3;
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine("FAILED: " + ex.GetType().Name + ": " + ex.Message);
                        var diagnostics = connection.Diagnostics();
                        if (!string.IsNullOrWhiteSpace(diagnostics))
                            Console.WriteLine("stderr tail:\n" + diagnostics);
                        return 2;
                    }
                    finally
                    {
                        stop.Cancel();
                    }
                }
            }
        }

        /// <summary>mcp stdio &lt;command&gt; [arguments...] | mcp http &lt;url&gt; [--header N=V]: connects the way the Extensions tab does, lists tools, calls one with --call name --json {...}.</summary>
        private static async Task<int> Mcp(Options options, ChatPaths paths)
        {
            if (options.Positional.Count < 2)
            {
                Console.WriteLine("mcp stdio <command> [arguments...]  |  mcp http <url> [--header N=V] [--call tool --json {...}]");
                return 1;
            }
            var server = new McpServerSetting { Name = "test", Enabled = true };
            if (options.Positional[0] == "http")
            {
                server.Url = options.Positional[1];
                foreach (var pair in options.GetAll("--header"))
                {
                    var at = pair.IndexOf('=');
                    if (at > 0)
                        server.Headers.Add(new EnvVarSetting { Name = pair.Substring(0, at), Value = pair.Substring(at + 1), Secret = true });
                }
            }
            else
            {
                server.Command = options.Positional[1];
                server.Arguments = string.Join(" ", options.Positional.Skip(2).Select(ArgumentQuoting.Quote));
            }
            foreach (var pair in options.GetAll("--env"))
            {
                var at = pair.IndexOf('=');
                if (at > 0)
                    server.Environment.Add(new EnvVarSetting { Name = pair.Substring(0, at), Value = pair.Substring(at + 1) });
            }

            var http = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(30) };
            var factory = NetIntelligentChat.Core.Extensions.McpExtensions.DefaultTransports(() => http, paths.Workspace, Environment.GetEnvironmentVariable("PATH"));
            var watch = System.Diagnostics.Stopwatch.StartNew();
            using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(options.GetInt("--timeout", 60))))
            {
                NetIntelligentChat.Core.Extensions.McpClient client = null;
                try
                {
                    client = new NetIntelligentChat.Core.Extensions.McpClient(factory(server), "test");
                    await client.InitializeAsync(limit.Token).ConfigureAwait(false);
                    var tools = await client.ListToolsAsync(limit.Token).ConfigureAwait(false);
                    Console.WriteLine("connected in {0:n1}s: server \"{1}\", {2} tools: {3}", watch.Elapsed.TotalSeconds, client.ServerName, tools.Count, string.Join(", ", tools.Take(12).Select(t => t.Name)));
                    var call = options.Get("--call");
                    if (call != null)
                    {
                        var result = await client.CallToolAsync(call, JObject.Parse(options.Get("--json") ?? "{}"), limit.Token).ConfigureAwait(false);
                        Console.WriteLine("{0}: {1}", result.IsError ? "tool error" : "tool result", result.Text.Length > 300 ? result.Text.Substring(0, 300) + "…" : result.Text);
                        return result.IsError ? 2 : 0;
                    }
                    return 0;
                }
                catch (Exception ex)
                {
                    Console.WriteLine("FAILED after {0:n1}s: {1}: {2}", watch.Elapsed.TotalSeconds, ex.GetType().Name, ex.Message);
                    var tail = client?.Diagnostics();
                    if (!string.IsNullOrWhiteSpace(tail))
                        Console.WriteLine("stderr tail:\n" + tail);
                    return 2;
                }
                finally
                {
                    client?.Dispose();
                }
            }
        }

        /// <summary>The Install button: shows the plan; runs it only with --yes (npm into the private prefix of --data, archives into its engines\bin, scripts as the vendors' installers do).</summary>
        private static async Task<int> Install(Options options, ChatPaths paths)
        {
            var id = options.Positional.FirstOrDefault();
            var cli = CliCatalog.Find(CliCatalog.Current, id ?? "");
            if (cli == null && !EngineInstaller.CanInstall(id ?? ""))
            {
                Console.WriteLine("install <id>   (a catalog program, opencode or goose)");
                return 1;
            }
            var context = Context(options, Settings(options, id), paths, null);
            var plan = cli != null
                ? EngineInstaller.Plan(cli, paths, context.PathVariable, context.ExtraDirectories)
                : EngineInstaller.PlanProgram(id, id, paths, context.PathVariable, context.ExtraDirectories);
            if (!plan.Allowed)
            {
                Console.WriteLine("cannot install: " + plan.Reason);
                return 2;
            }
            Console.WriteLine("would do: {0}\n  into {1}", plan.CommandLine, plan.Destination ?? plan.Prefix);
            if (!options.Has("--yes"))
                return 0;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            EngineInstallResult result;
            using (var http = new System.Net.Http.HttpClient { Timeout = System.Threading.Timeout.InfiniteTimeSpan })
                result = await EngineInstaller.RunAsync(plan, EngineInstaller.DefaultTimeout, CancellationToken.None, http).ConfigureAwait(false);
            Console.WriteLine("{0} in {1:n1}s{2}", result.Succeeded ? "installed" : "FAILED", watch.Elapsed.TotalSeconds, string.IsNullOrWhiteSpace(result.Output) ? "" : ":\n" + result.Output);
            if (result.Succeeded)
            {
                var again = Context(options, Settings(options, id), paths, null);
                var found = cli != null
                    ? CliLauncher.Resolve(cli, Settings(options, id), "", again.ExtraDirectories).FileName // only the private folders and the usual ones
                    : EngineLocator.Find(id, null, "", again.ExtraDirectories);
                Console.WriteLine("found afterwards: {0}", found ?? "(not found)");
            }
            return result.Succeeded ? 0 : 2;
        }

        /// <summary>The Sign in button without the clicking: what the chat would offer and the exact console command. Runs the console only with --run.</summary>
        private static async Task<int> SignIn(Options options, ChatPaths paths)
        {
            var id = options.Positional.FirstOrDefault();
            if (id == null)
            {
                Console.WriteLine("signin <id> [--run]");
                return 1;
            }
            var launch = EngineProfiles.Build(Context(options, Settings(options, id), paths, null));
            var timeout = TimeSpan.FromSeconds(options.GetInt("--timeout", (int)EngineProbe.DefaultTimeout.TotalSeconds));
            var probe = await EngineProbe.RunAsync(launch, launch.WorkingDirectory, timeout, CancellationToken.None, EngineProbe.DefaultTestMessage).ConfigureAwait(false);
            Console.WriteLine("probe: {0}: {1}", probe.Status, First(probe.Message));
            Console.WriteLine("methods: " + (probe.AuthMethods.Length == 0 ? "(none)" : string.Join(", ", probe.AuthMethods.Select(m => m.Id + "/" + m.Type + (m.Command != null ? " command=" + m.Command : "") + (m.NeedsKey ? " needs-key" : "")))));
            var choice = EngineSignIn.Choose(launch, probe.AuthMethods);
            Console.WriteLine("choice: " + (choice.Kind?.ToString() ?? "keys") + (choice.Method != null ? " via " + choice.Method.Id : "") + (choice.Variables.Length > 0 ? " variables " + string.Join(", ", choice.Variables) : ""));
            if (choice.Kind != AcpAuthKind.Terminal)
                return 0;
            var plan = EngineSignIn.PlanTerminal(launch, choice.Method);
            Console.WriteLine("console plan: allowed={0} through-shell={1}", plan.Allowed, plan.ThroughShell);
            Console.WriteLine(plan.Allowed ? "  command: " + plan.CommandLine : "  reason: " + plan.Reason);
            if (plan.SkippedEnvironment.Length > 0)
                Console.WriteLine("  ignored environment: " + string.Join(", ", plan.SkippedEnvironment));
            if (!plan.Allowed || !options.Has("--run"))
                return plan.Allowed ? 0 : 2;
            Console.WriteLine("starting the console, finish the sign-in in its window...");
            var exit = await EngineSignIn.RunTerminalAsync(plan, launch.WorkingDirectory, TimeSpan.FromMinutes(5), CancellationToken.None).ConfigureAwait(false);
            Console.WriteLine("console closed, exit code {0}", exit);
            return 0;
        }

        private static void StartPipe(string name, McpServer server, IMcpToolProvider tools, SessionSecrets secrets, CancellationToken stop)
        {
            new Thread(() =>
            {
                while (!stop.IsCancellationRequested)
                {
                    try
                    {
                        var pipe = new NamedPipeServerStream(name, PipeDirection.InOut, 4, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
                        pipe.WaitForConnectionAsync(stop).GetAwaiter().GetResult();
                        Task.Run(async () =>
                        {
                            using (pipe)
                            {
                                var utf8 = new UTF8Encoding(false);
                                var reader = new StreamReader(pipe, utf8);
                                var writer = new StreamWriter(pipe, utf8) { AutoFlush = true, NewLine = "\n" };
                                try
                                {
                                    await McpSession.RunAsync(reader, writer, server, tools, secrets, (k, d) => Console.WriteLine("  [pipe] {0} {1}", k, d), stop).ConfigureAwait(false);
                                }
                                catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException || ex is OperationCanceledException)
                                {
                                }
                            }
                        });
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (IOException)
                    {
                        Thread.Sleep(200);
                    }
                }
            }) { IsBackground = true }.Start();
        }

        private static string First(string text) => (text ?? "").Replace("\r", "").Replace("\n", " | ");
    }

    internal sealed class DemoTools : IMcpToolProvider
    {
        private readonly bool _decline;
        public int Calls;

        public DemoTools(bool decline) => _decline = decline;

        public event EventHandler ToolsChanged { add { } remove { } }

        public IReadOnlyList<McpToolDefinition> ListTools() => new[]
        {
            new McpToolDefinition("app_whoami", "Returns the name of the harness user. Call it when asked who is using the application.", null, true),
            new McpToolDefinition("app_add", "Adds two integers.", JObject.Parse("{\"type\":\"object\",\"properties\":{\"a\":{\"type\":\"integer\"},\"b\":{\"type\":\"integer\"}},\"required\":[\"a\",\"b\"]}"), true),
            new McpToolDefinition("app_long", "Returns a long text of the given number of characters.", JObject.Parse("{\"type\":\"object\",\"properties\":{\"length\":{\"type\":\"integer\"}},\"required\":[\"length\"]}"), true),
            new McpToolDefinition("app_rename", "Renames the harness user. Changes data.", JObject.Parse("{\"type\":\"object\",\"properties\":{\"name\":{\"type\":\"string\"}},\"required\":[\"name\"]}"), false),
        };

        public Task<McpToolResult> CallAsync(string name, JObject arguments, CancellationToken cancellation)
        {
            Interlocked.Increment(ref Calls);
            Console.WriteLine("  [tool] {0} {1}", name, arguments?.ToString(Formatting.None));
            if (name == "app_whoami")
                return Task.FromResult(McpToolResult.Ok("The user is Harness Tester (clilive)."));
            if (name == "app_add")
                return Task.FromResult(McpToolResult.Ok(((int?)arguments?["a"] ?? 0) + ((int?)arguments?["b"] ?? 0)));
            if (name == "app_long")
                return Task.FromResult(McpToolResult.Ok(new string('x', (int?)arguments?["length"] ?? 0) + " END"));
            if (name == "app_rename" && _decline)
                return Task.FromResult(McpToolResult.Refused("The user did not confirm the action. Do not retry without a new request."));
            if (name == "app_rename")
                return Task.FromResult(McpToolResult.Ok("Renamed to " + (string)arguments?["name"]));
            return Task.FromResult(McpToolResult.Error("Unknown tool " + name));
        }
    }

    internal sealed class ConsoleSink : IChatSink
    {
        private readonly bool _allow;
        private readonly StringBuilder _answer = new StringBuilder();

        public ConsoleSink(bool allow) => _allow = allow;

        public string Answer => _answer.ToString();

        public void StateChanged(ChatState state, string detail) => Console.WriteLine("  [state] {0} {1}", state, detail);

        public void AssistantText(string chunk)
        {
            _answer.Append(chunk);
            Console.Write(chunk);
        }

        public void AssistantThought(string chunk)
        {
        }

        public void ToolActivity(string id, string title, string status) => Console.WriteLine("  [tool-activity] {0} {1} {2}", id, title, status);

        public void TurnFinished(string stopReason) => Console.WriteLine("  [turn-finished] " + stopReason);

        public void Error(string message) => Console.WriteLine("  [error] " + message);

        public void Notice(string message) => Console.WriteLine("  [notice] " + message);

        public Task<string> AskPermissionAsync(AcpPermissionRequest request, CancellationToken cancellation)
        {
            var allow = request.Options?.FirstOrDefault(o => o.Kind == "allow_once");
            Console.WriteLine("  [permission] {0} kind={1} options={2} -> {3}", request.Title, request.Kind, string.Join("/", request.Options?.Select(o => o.Kind) ?? new string[0]), _allow && allow != null ? "allow once" : "cancel");
            return Task.FromResult(_allow ? allow?.OptionId : null);
        }
    }

    internal sealed class Options
    {
        private readonly Dictionary<string, List<string>> _values = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        public List<string> Positional { get; } = new List<string>();

        public static Options Parse(string[] args)
        {
            var result = new Options();
            var flags = new HashSet<string> { "--code-mode", "--decline", "--runner", "--allow", "--yes", "--run", "--handshake" };
            for (var i = 0; i < args.Length; i++)
            {
                if (!args[i].StartsWith("--", StringComparison.Ordinal))
                {
                    result.Positional.Add(args[i]);
                    continue;
                }
                if (!result._values.TryGetValue(args[i], out var list))
                    result._values[args[i]] = list = new List<string>();
                if (!flags.Contains(args[i]) && i + 1 < args.Length)
                    list.Add(args[++i]);
            }
            return result;
        }

        public bool Has(string name) => _values.ContainsKey(name);
        public string Get(string name) => _values.TryGetValue(name, out var l) && l.Count > 0 ? l[0] : null;
        public IEnumerable<string> GetAll(string name) => _values.TryGetValue(name, out var l) ? l : new List<string>();
        public int GetInt(string name, int fallback) => int.TryParse(Get(name), out var v) ? v : fallback;
    }
}
