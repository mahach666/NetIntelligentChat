using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jint;
using Jint.Native;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Localization;
using NetIntelligentChat.Core.Mcp;
using NetIntelligentChat.Core.Rpc;
using Js = Acornima.Ast;

namespace NetIntelligentChat.Core.Tools
{
    /// <summary>Code Mode for hosts that supply their own provider or transport.</summary>
    public static class CodeModeExtensions
    {
        /// <summary>The gateway manages a wrapped IToolSession. Plain providers stay caller-owned.</summary>
        public static CodeModeToolProvider UseCodeMode(this IMcpToolProvider source, CodeModeOptions options = null) =>
            new CodeModeToolProvider(source, options);
    }

    /// <summary>Limits and names of the Code Mode gateway.</summary>
    public sealed class CodeModeOptions
    {
        /// <summary>Name of the discovery tool exposed to the model. Default: search.</summary>
        public string SearchToolName { get; set; } = "search";

        /// <summary>Name of the code execution tool exposed to the model. Default: execute.</summary>
        public string ExecuteToolName { get; set; } = "execute";

        /// <summary>Maximum characters returned by search or execute. Oversized JSON fails. Long text is marked and shortened.</summary>
        public int MaxResultChars { get; set; } = 120000;

        /// <summary>Maximum characters per upstream result. Larger results reject the tool call before parsing.</summary>
        public int MaxToolResultChars { get; set; } = 250000;

        /// <summary>Maximum number of upstream tool calls in one execute script.</summary>
        public int MaxToolCalls { get; set; } = 100;

        /// <summary>Maximum number of search results returned by the search(query) helper (unless limit is passed).</summary>
        public int SearchLimit { get; set; } = 20;

        /// <summary>Maximum time a script may wait for an upstream tool call (confirmations may take minutes).</summary>
        public TimeSpan ToolAwaitTimeout { get; set; } = TimeSpan.FromMinutes(15);

        /// <summary>Statement budget for one script.</summary>
        public int MaxStatements { get; set; } = 200000;

        /// <summary>Memory budget of the JavaScript sandbox in bytes (Jint constraint, best effort: checked after allocations).</summary>
        public long MemoryLimitBytes { get; set; } = 64L * 1024 * 1024;

        /// <summary>Maximum recursion depth in JavaScript.</summary>
        public int MaxRecursionDepth { get; set; } = 64;

        /// <summary>Maximum number of upstream images attached to one execute result.</summary>
        public int MaxImages { get; set; } = 8;

        /// <summary>Maximum length of a string produced by repeat/pad helpers (guards those large single allocations; not a full memory cap).</summary>
        public int MaxStringLength { get; set; } = 8 * 1024 * 1024;

        /// <summary>Maximum JavaScript array length passed to the Jint constraint.</summary>
        public int MaxArraySize { get; set; } = 1000000;

        /// <summary>Timeout for JavaScript regular expressions inside the sandbox.</summary>
        public TimeSpan RegexTimeout { get; set; } = TimeSpan.FromSeconds(2);
    }

    /// <summary>
    /// Code Mode gateway: wraps an existing <see cref="IMcpToolProvider"/> and exposes only two tools to the model,
    /// <c>search</c> (discover tool names, descriptions and TypeScript-like signatures) and <c>execute</c> (run a JavaScript
    /// async arrow function against the wrapped tools). Scripts run in an isolated Jint interpreter without file, network,
    /// environment or CLR access; every upstream call goes through the wrapped provider and therefore keeps its access mode,
    /// confirmation cards, file policy, logging and result sets.
    /// </summary>
    public sealed class CodeModeToolProvider : IToolSession, IPromptNoteSource, IToolDescriber
    {
        private const string WaitHelp = "Inside execute only, use await sleep(ms) for a short pause (1-30000 ms) or await waitFor(async () => condition, {interval:1000, timeout:30000}) to poll reads until truthy. " +
            "Interval >= 250 ms. Total delays <= 60000 ms per script. Never print sleep in chat, poll writes or retry a refusal. Return large integer IDs unchanged as decimal strings.";

        private const int MaxSearchLimit = 100;

        private readonly IMcpToolProvider _source;
        private readonly CodeModeOptions _options;
        private int _disposed;
        private readonly SemaphoreSlim _callGate = new SemaphoreSlim(1, 1);

        public CodeModeToolProvider(IMcpToolProvider source, CodeModeOptions options = null)
        {
            _source = source ?? throw new ArgumentNullException(nameof(source));
            _options = options ?? new CodeModeOptions();
            if (string.IsNullOrWhiteSpace(_options.SearchToolName))
                throw new ArgumentException("SearchToolName must not be empty.", nameof(options));
            if (string.IsNullOrWhiteSpace(_options.ExecuteToolName))
                throw new ArgumentException("ExecuteToolName must not be empty.", nameof(options));
            if (string.Equals(_options.SearchToolName, _options.ExecuteToolName, StringComparison.Ordinal))
                throw new ArgumentException("SearchToolName and ExecuteToolName must differ.", nameof(options));
            _source.ToolsChanged += OnSourceToolsChanged;
        }

        public event EventHandler ToolsChanged;

        private void OnSourceToolsChanged(object sender, EventArgs e) => ToolsChanged?.Invoke(this, EventArgs.Empty);

        public Task InitializeAsync(CancellationToken cancellation) =>
            (_source as IToolSession)?.InitializeAsync(cancellation) ?? Task.CompletedTask;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
                return;
            _source.ToolsChanged -= OnSourceToolsChanged;
            (_source as IToolSession)?.Dispose();
        }

        public IReadOnlyList<McpToolDefinition> ListTools()
        {
            var hasWrite = ReadCatalog().Any(t => !t.ReadOnly);
            return new[]
            {
                new McpToolDefinition(_options.SearchToolName, SearchDescription(), CodeSchema(), true),
                new McpToolDefinition(_options.ExecuteToolName, ExecuteDescription(!hasWrite), CodeSchema(), !hasWrite),
            };
        }

        public async Task<McpToolResult> CallAsync(string name, JObject arguments, CancellationToken cancellation)
        {
            var search = string.Equals(name, _options.SearchToolName, StringComparison.Ordinal);
            if (!search && !string.Equals(name, _options.ExecuteToolName, StringComparison.Ordinal))
                return McpToolResult.Error("Unknown tool: " + name + ". Code Mode exposes only " + _options.SearchToolName + " and " + _options.ExecuteToolName + ".");

            var code = arguments?["code"];
            if (code?.Type != JTokenType.String || string.IsNullOrWhiteSpace((string)code))
                return McpToolResult.Error("Code Mode requires a non-empty `code` string (an async arrow function).");

            cancellation.ThrowIfCancellationRequested();
            List<ToolMeta> catalog;
            try
            {
                catalog = ReadCatalog().Select(t => new ToolMeta(t)).ToList();
            }
            catch (Exception ex) when (!(ex is OperationCanceledException))
            {
                return McpToolResult.Error("Code Mode could not load the tool catalog: " + DescribeException(ex));
            }

            return search
                ? await RunSearchAsync((string)code, catalog, cancellation).ConfigureAwait(false)
                : await RunExecuteAsync((string)code, catalog, cancellation).ConfigureAwait(false);
        }

        /// <summary>Names the call by what the script works with: the tools it calls, or what it looks for. Without a script yet (or with a broken one) only the kind of the call.</summary>
        public string Describe(string toolName, JObject arguments)
        {
            var search = string.Equals(toolName, _options.SearchToolName, StringComparison.Ordinal);
            if (!search && !string.Equals(toolName, _options.ExecuteToolName, StringComparison.Ordinal))
                return null;
            var code = arguments?["code"];
            var calls = code?.Type == JTokenType.String ? Calls((string)code) : Enumerable.Empty<Js.CallExpression>();
            var names = string.Join(", ", calls.SelectMany(search ? (Func<Js.CallExpression, IEnumerable<string>>)SearchedFor : CalledTool)
                .Where(n => !string.IsNullOrWhiteSpace(n)).Distinct());
            if (names.Length == 0)
                return search ? Loc.T("Tool search") : Loc.T("Script");
            return search ? Loc.F("Tool search: {0}", names) : Loc.F("Script: {0}", names);
        }

        /// <summary>All function calls of the script in the order they are written.</summary>
        private static IEnumerable<Js.CallExpression> Calls(string code)
        {
            FunctionSource(code, out var script);
            var nodes = new Stack<Js.Node>();
            if (script != null)
                nodes.Push(script);
            while (nodes.Count > 0)
            {
                var node = nodes.Pop();
                if (node is Js.CallExpression call)
                    yield return call;
                var children = new List<Js.Node>();
                foreach (var child in node.ChildNodes)
                    children.Add(child);
                for (var i = children.Count - 1; i >= 0; i--)
                    nodes.Push(children[i]);
            }
        }

        /// <summary>search('query') and describe('name') or describe(['name1', 'name2']).</summary>
        private static IEnumerable<string> SearchedFor(Js.CallExpression call)
        {
            if (!(call.Callee is Js.Identifier function) || (function.Name != "search" && function.Name != "describe") || call.Arguments.Count == 0)
                yield break;
            if (call.Arguments[0] is Js.ArrayExpression list)
            {
                foreach (var element in list.Elements)
                    yield return TextOf(element);
            }
            else
            {
                yield return TextOf(call.Arguments[0]);
            }
        }

        /// <summary>tools.name(...), tools['name'](...) and tools.call('name', ...). The helpers search and describe only look at the catalog.</summary>
        private static IEnumerable<string> CalledTool(Js.CallExpression call)
        {
            if (!(call.Callee is Js.MemberExpression member) || !(member.Object is Js.Identifier owner) || owner.Name != "tools")
                yield break;
            var name = member.Computed ? TextOf(member.Property) : (member.Property as Js.Identifier)?.Name;
            if (name == "call")
                name = call.Arguments.Count > 0 ? TextOf(call.Arguments[0]) : null;
            if (name != "search" && name != "describe")
                yield return name;
        }

        private static string TextOf(Js.Node node) => (node as Js.StringLiteral)?.Value;

        public string PromptNotes()
        {
            var sb = new StringBuilder();
            var notes = (_source as IPromptNoteSource)?.PromptNotes();
            if (!string.IsNullOrWhiteSpace(notes))
                sb.AppendLine(notes);
            sb.AppendLine("Code Mode is active. Use `" + _options.SearchToolName + "` for discovery and `" + _options.ExecuteToolName + "` to call the tools described above.");
            sb.AppendLine("Use async JavaScript functions. If the name and arguments are known, go straight to " + _options.ExecuteToolName + " with await tools.<tool_name>(argsObject) or await tools.call(name, argsObject). Otherwise get several signatures in one search script. Use describe(['name1','name2']) only for full schemas.");
            sb.AppendLine("Await every call. Return only the fields needed. Respect the active access mode. Stop on a declined action. Verify writes before retrying because completed operations are not rolled back.");
            sb.AppendLine(WaitHelp);
            return sb.ToString();
        }

        private static JObject CodeSchema() => ToolArgs.Schema(new JObject
        {
            ["code"] = ToolArgs.Str("JavaScript async arrow function, its body with return, or a single expression. Each call has fresh variables."),
        }, "code");

        private string SearchDescription()
        {
            return "Discover tools without calling them. Pass code like async () => search('query', 3) for [{name, args, summary, readOnly}]. " +
                "args lists object fields (? means optional). Combine queries in one script. Only for full schemas use describe(name) or describe([name1, name2]) for an ordered array. Missing tools return null.";
        }

        private string ExecuteDescription(bool readOnly)
        {
            return "Run an async JavaScript function. When arguments are known, skip discovery. Example: async () => { const r = await tools.call('name', {id: 1}); return r.id; }. " +
                "Use await tools.<tool_name>(argsObject) or await tools.call(name, argsObject). Combine related steps in one script. search(query, limit) and describe(nameOrNames) work here too. " +
                WaitHelp + " " +
                "Upstream objects are parsed from JSON; errors and declined confirmations reject the promise with an Error. Return a concise JSON-serializable value; objects are serialized and strings returned as-is. " +
                "Tool calls keep the same access mode, confirmation cards, file policy, result sets and logging as direct calls" + (readOnly ? " (the wrapped tools are currently read-only)." : "; the active confirmation policy applies.") +
                " Sandbox limits: " + _options.MaxToolCalls.ToString(CultureInfo.InvariantCulture) + " tool calls, " + _options.MaxStatements.ToString(CultureInfo.InvariantCulture) + " statements, " + _options.MaxArraySize.ToString(CultureInfo.InvariantCulture) + " array elements, " + _options.MaxStringLength.ToString(CultureInfo.InvariantCulture) + " characters per repeat/pad string; tool calls are serialized; no filesystem, network, environment or CLR access.";
        }

        private IReadOnlyList<McpToolDefinition> ReadCatalog() =>
            _source.ListTools() ?? throw new InvalidOperationException("The tool provider returned a null catalog.");

        private async Task<McpToolResult> RunSearchAsync(string code, List<ToolMeta> catalog, CancellationToken cancellation)
        {
            try
            {
                var engine = CreateEngine();
                engine.SetValue("__search", new Func<string, double, string>((query, limit) => SearchJson(catalog, query, limit)));
                engine.SetValue("__describe", new Func<string, string>(name => DescribeJson(catalog, name)));
                InstallStringGuards(engine);
                await engine.ExecuteAsync(SearchBootstrap, cancellationToken: cancellation).ConfigureAwait(false);
                var result = await engine.EvaluateAsync(WrapScript(code), cancellationToken: cancellation).ConfigureAwait(false);
                return McpToolResult.Ok(FormatFinalValue(result, _options.MaxResultChars));
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                return McpToolResult.Error("Code Mode search failed: " + DescribeException(ex));
            }
        }

        private async Task<McpToolResult> RunExecuteAsync(string code, List<ToolMeta> catalog, CancellationToken cancellation)
        {
            var names = new HashSet<string>(catalog.Select(m => m.Definition.Name), StringComparer.Ordinal);
            var images = new List<ToolImage>();
            var imageLock = new object();
            var pending = new List<Task>();
            var pendingLock = new object();
            var calls = 0;
            var sawDecline = false;
            using (var callCts = CancellationTokenSource.CreateLinkedTokenSource(cancellation))
            {
                var callToken = callCts.Token;
                McpToolResult outcome = null;
                try
                {
                    var engine = CreateEngine();
                    Func<string, string, Task<string>> invoke = async (name, argsJson) =>
                    {
                        var callNumber = Interlocked.Increment(ref calls);
                        if (callNumber > Math.Max(1, _options.MaxToolCalls))
                            return ToolEnvelopeError("Code Mode tool call budget exceeded (" + _options.MaxToolCalls.ToString(CultureInfo.InvariantCulture) + " calls per execute). Return a smaller result or split the task.", false);
                        if (string.IsNullOrEmpty(name) || !names.Contains(name))
                            return ToolEnvelopeError("Unknown or unavailable tool in this access mode: " + (name ?? "") + ". Use search/describe to find available tools.", false);
                        JObject toolArgs;
                        try
                        {
                            toolArgs = string.IsNullOrWhiteSpace(argsJson) ? new JObject() : JsonRpc.ParseObject(argsJson);
                        }
                        catch (Exception ex)
                        {
                            return ToolEnvelopeError("Arguments for tool " + name + " must be a JSON object: " + ex.Message, false);
                        }
                        await _callGate.WaitAsync(callToken).ConfigureAwait(false);
                        try
                        {
                            var result = await _source.CallAsync(name, toolArgs, callToken).ConfigureAwait(false);
                            if (result == null)
                                return ToolEnvelopeError("Tool " + name + " returned no result.", false);
                            if (result.Images != null && result.Images.Count > 0)
                            {
                                lock (imageLock)
                                {
                                    foreach (var image in result.Images)
                                    {
                                        if (images.Count >= Math.Max(0, _options.MaxImages)) break;
                                        images.Add(image);
                                    }
                                }
                            }
                            if (result.IsDeclined)
                                sawDecline = true;
                            if (result.IsError || result.IsDeclined)
                                return ToolEnvelopeError(string.IsNullOrEmpty(result.Text) ? (result.IsDeclined ? "The user declined the action." : "Tool " + name + " failed.") : result.Text, result.IsDeclined);
                            // A truncated JSON object would silently become a string in JavaScript.
                            if (_options.MaxToolResultChars > 0 && result.Text?.Length > _options.MaxToolResultChars)
                                return ToolEnvelopeError("Result of " + name + " exceeds " + _options.MaxToolResultChars.ToString(CultureInfo.InvariantCulture) +
                                    " characters. Request fewer rows or fields. Check any changes before retrying.", false);
                            return ToolEnvelopeOk(result.Text);
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch (Exception ex)
                        {
                            return ToolEnvelopeError("Tool " + name + " failed: " + DescribeException(ex), false);
                        }
                        finally
                        {
                            _callGate.Release();
                        }
                    };
                    engine.SetValue("__invoke", new Func<string, string, Task<string>>((name, argsJson) =>
                    {
                        var call = invoke(name, argsJson);
                        lock (pendingLock)
                            pending.Add(call);
                        return call;
                    }));
                    engine.SetValue("__search", new Func<string, double, string>((query, limit) => SearchJson(catalog, query, limit)));
                    engine.SetValue("__describe", new Func<string, string>(name => DescribeJson(catalog, name)));
                    // Delays share the script lifetime, but never hold the upstream tool semaphore.
                    var clock = Stopwatch.StartNew();
                    var remainingMs = 60000;
                    var remainingDelays = 256;
                    engine.SetValue("__elapsed", new Func<double>(() => clock.ElapsedMilliseconds));
                    engine.SetValue("__delay", new Func<double, Task<bool>>(ms =>
                    {
                        lock (pendingLock)
                        {
                            if (!(ms >= 1 && ms <= 30000) || ms != Math.Truncate(ms) ||
                                ms > remainingMs || remainingDelays == 0)
                                return Task.FromResult(false);
                            remainingMs -= (int)ms;
                            remainingDelays--;
                            var delay = DelayAsync((int)ms, callToken);
                            pending.Add(delay);
                            return delay;
                        }
                    }));
                    engine.SetValue("__toolNames", new JArray(catalog.Select(m => m.Definition.Name)).ToString(Formatting.None));
                    InstallStringGuards(engine);
                    await engine.ExecuteAsync(ExecuteBootstrap, cancellationToken: cancellation).ConfigureAwait(false);
                    var result = await engine.EvaluateAsync(WrapScript(code), cancellationToken: cancellation).ConfigureAwait(false);
                    var text = FormatFinalValue(result, _options.MaxResultChars);
                    List<ToolImage> attached;
                    lock (imageLock)
                        attached = images.Count == 0 ? null : images.ToList();
                    outcome = attached == null ? McpToolResult.Ok(text) : McpToolResult.OkWithImages(text, attached);
                }
                catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    var message = DescribeException(ex, out var declined);
                    outcome = sawDecline && declined
                        ? McpToolResult.Refused(message)
                        : McpToolResult.Error("Code Mode execute failed: " + message);
                }
                finally
                {
                    // Do not let an un-awaited upstream call outlive execute: cancel it and wait for every started call to settle
                    // before returning the result or the error.
                    callCts.Cancel();
                    Task[] remaining;
                    lock (pendingLock)
                        remaining = pending.ToArray();
                    if (remaining.Length > 0)
                    {
                        try
                        {
                            await Task.WhenAll(remaining).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) when (callToken.IsCancellationRequested)
                        {
                            // Cancellation of unfinished calls is expected during cleanup.
                        }
                    }
                }
                return outcome;
            }
        }

        private static async Task<bool> DelayAsync(int milliseconds, CancellationToken cancellation)
        {
            await Task.Delay(milliseconds, cancellation).ConfigureAwait(false);
            return true;
        }

        private Engine CreateEngine()
        {
            var options = _options;
            var engine = new Engine(opts =>
            {
                opts.ExperimentalFeatures = ExperimentalFeature.TaskInterop;
                opts.AgentCanSuspend = false;
                opts.MaxStatements(Math.Max(1, options.MaxStatements));
                // Do not set TimeoutInterval: Jint counts wall-clock time including awaited confirmations; a slow user card would fail an already-applied write.
                // Busy loops are bounded by MaxStatements, regexes by RegexTimeout and allocations by the memory/allocation guards.
                opts.LimitMemory(Math.Max(1024 * 1024, options.MemoryLimitBytes));
                opts.Constraints.MaxRecursionDepth = Math.Max(1, options.MaxRecursionDepth);
                opts.Constraints.MaxArraySize = (uint)Math.Max(1, options.MaxArraySize);
                opts.Constraints.RegexTimeout = options.RegexTimeout > TimeSpan.Zero ? options.RegexTimeout : TimeSpan.FromSeconds(2);
                opts.Constraints.PromiseTimeout = options.ToolAwaitTimeout > TimeSpan.Zero ? options.ToolAwaitTimeout : TimeSpan.FromMinutes(15);
                opts.Host.StringCompilationAllowed = false;
            });
            return engine;
        }

        private void InstallStringGuards(Engine engine)
        {
            engine.SetValue("__maxStringLength", (double)Math.Max(1024, _options.MaxStringLength));
            engine.Execute(StringGuardsBootstrap);
        }

        private const string StringGuardsBootstrap = @"(function () {
  const max = globalThis.__maxStringLength;
  delete globalThis.__maxStringLength;
  const repeat = String.prototype.repeat;
  String.prototype.repeat = function (count) {
    const n = Number(count);
    if (Number.isFinite(n) && n > 0 && this.length > 0 && Math.trunc(n) > Math.floor(max / this.length)) {
      throw new RangeError('Code Mode: string length limit exceeded');
    }
    return repeat.call(this, count);
  };
  for (const method of ['padStart', 'padEnd']) {
    const original = String.prototype[method];
    String.prototype[method] = function (targetLength, padString) {
      const n = Number(targetLength);
      if (Number.isFinite(n) && n > max) throw new RangeError('Code Mode: string length limit exceeded');
      return original.call(this, targetLength, padString);
    };
  }
})();";

        private const string SearchBootstrap = @"(function () {
  const rawSearch = globalThis.__search;
  const rawDescribe = globalThis.__describe;
  delete globalThis.__search;
  delete globalThis.__describe;
  globalThis.search = function (query, limit) {
    const raw = rawSearch(query === undefined || query === null ? '' : String(query), limit === undefined || limit === null ? 0 : Number(limit));
    return JSON.parse(raw);
  };
  const one = name => JSON.parse(rawDescribe(name === undefined || name === null ? '' : String(name)));
  globalThis.describe = function (name) {
    if (!Array.isArray(name)) return one(name);
    if (name.length > 100) throw new RangeError('describe accepts at most 100 names');
    return name.map(one);
  };
})();";

        private const string ExecuteBootstrap = SearchBootstrap + @"(function () {
  const delay = globalThis.__delay;
  const elapsed = globalThis.__elapsed;
  delete globalThis.__delay;
  delete globalThis.__elapsed;
  const integer = Number.isInteger;
  const pause = async function (ms) {
    if (!integer(ms) || ms < 1 || ms > 30000) throw new RangeError('sleep expects 1-30000 integer milliseconds');
    if (!await delay(ms)) throw new RangeError('Code Mode wait budget exceeded (60000 ms or 256 delays per execute)');
  };
  globalThis.sleep = pause;
  globalThis.waitFor = async function (predicate, options = {}) {
    if (typeof predicate !== 'function') throw new TypeError('waitFor expects a predicate function');
    if (!options || typeof options !== 'object' || Array.isArray(options)) throw new TypeError('waitFor expects an options object');
    const { interval = 1000, timeout = 30000 } = options;
    if (!integer(interval) || interval < 250 || interval > 30000) throw new RangeError('waitFor interval must be 250-30000 integer milliseconds');
    if (!integer(timeout) || timeout < 1 || timeout > 60000) throw new RangeError('waitFor timeout must be 1-60000 integer milliseconds');
    const end = elapsed() + timeout;
    while (elapsed() < end) {
      const result = await predicate();
      const left = end - elapsed();
      if (left <= 0) break;
      if (result) return result;
      await pause(left < interval ? left : interval);
    }
    throw new Error('waitFor timed out after ' + timeout + ' ms');
  };
  // JSON.parse supplies the original token even if converting it to Number lost precision.
  const exactInteger = (key, value, context) =>
    typeof value === 'number' && !Number.isSafeInteger(value) && /^-?[0-9]+$/.test(context.source)
      ? context.source : value;
  const rawInvoke = globalThis.__invoke;
  const rawNames = globalThis.__toolNames;
  delete globalThis.__invoke;
  delete globalThis.__toolNames;
  const names = rawNames ? JSON.parse(rawNames) : [];
  // Host tools take precedence. Both invocation styles use the same visible catalog.
  const helpers = Object.create(null);
  if (!names.includes('search')) {
    helpers.search = async function (args, limit) {
      if (typeof args === 'string') return globalThis.search(args, limit);
      if (!args || typeof args.query !== 'string') throw new TypeError('Use search(query, limit) or tools.search({query, limit}).');
      return globalThis.search(args.query, args.limit);
    };
  }
  if (!names.includes('describe')) {
    helpers.describe = async function (args) {
      const value = args && typeof args === 'object' && !Array.isArray(args) ? (args.names ?? args.name) : args;
      if (typeof value !== 'string' && !Array.isArray(value)) throw new TypeError('Use describe(name) or describe([name1, name2]).');
      return globalThis.describe(value);
    };
  }
  const call = async function (name, args) {
    if (typeof name === 'string' && helpers[name]) return helpers[name](args);
    const payload = args === undefined || args === null ? '{}' : JSON.stringify(args);
    const env = JSON.parse(await rawInvoke(String(name), payload));
    if (!env.ok) {
      const err = new Error(env.message || (env.declined ? 'The user declined the action.' : 'Tool call failed'));
      err.declined = !!env.declined;
      throw err;
    }
    const text = env.text || '';
    try {
      return /[0-9]{16}/.test(text) ? JSON.parse(text, exactInteger) : JSON.parse(text);
    } catch (_) { return text; }
  };
  const tools = Object.create(null);
  tools.call = call;
  Object.assign(tools, helpers);
  for (const name of names) {
    if (name === 'call') continue;
    tools[name] = async function (args) { return call(name, args); };
  }
  Object.defineProperty(globalThis, 'tools', { value: tools, enumerable: true, configurable: false, writable: false });
})();";

        /// <summary>The code of the model as an expression: a function body is put into a function. <paramref name="script"/> is null when the code has a syntax error.</summary>
        private static string FunctionSource(string code, out Js.Script script)
        {
            var trimmed = (code ?? "").Trim();
            while (trimmed.EndsWith(";", StringComparison.Ordinal))
                trimmed = trimmed.Substring(0, trimmed.Length - 1).TrimEnd();
            script = Parse("async () => (\n" + trimmed + "\n)");
            if (script != null)
                return trimmed;
            var function = "async () => {\n" + trimmed + "\n}";
            script = Parse(function);
            return function;
        }

        private static Js.Script Parse(string source)
        {
            try
            {
                return new Acornima.Parser().ParseScript(source);
            }
            catch (Acornima.SyntaxErrorException)
            {
                return null;
            }
        }

        private string WrapScript(string code)
        {
            // Decide before evaluation: a rejected promise or runtime error must never repeat a tool call.
            var trimmed = FunctionSource(code, out _);
            var limit = _options.MaxResultChars.ToString(CultureInfo.InvariantCulture);
            return "(async () => {\n  const __fn = (\n" + trimmed + "\n  );\n" +
                "  const __value = typeof __fn === 'function' ? await __fn() : await __fn;\n  if (typeof __value === 'string') return __value;\n" +
                "  const json = JSON.stringify(__value === undefined ? null : __value);\n" +
                "  if (" + limit + " > 0 && json && json.length > " + limit + ") " +
                "throw new RangeError('JSON result exceeds " + limit + " characters. Return fewer fields or rows. Check any changes before retrying.');\n" +
                "  return json;\n})()";
        }

        private static string FormatFinalValue(JsValue value, int maxChars)
        {
            if (value == null || value.IsUndefined() || value.IsNull())
                return "null";
            var text = value.IsString() ? value.AsString() : value.ToString();
            return TrimText(text ?? "", maxChars);
        }

        private static string ToolEnvelopeOk(string text) =>
            new JObject { ["ok"] = true, ["text"] = text ?? "" }.ToString(Formatting.None);

        private static string ToolEnvelopeError(string message, bool declined) =>
            new JObject { ["ok"] = false, ["declined"] = declined, ["message"] = message ?? "" }.ToString(Formatting.None);

        private static string TrimText(string text, int limit)
        {
            if (string.IsNullOrEmpty(text) || limit <= 0 || text.Length <= limit)
                return text ?? "";
            return text.Substring(0, limit) + "\n…[truncated: showing " + limit.ToString(CultureInfo.InvariantCulture) + " of " + text.Length.ToString(CultureInfo.InvariantCulture) + " characters]";
        }

        private static string DescribeException(Exception ex) => DescribeException(ex, out _);

        private static string DescribeException(Exception ex, out bool declined)
        {
            declined = false;
            while (ex is AggregateException aggregate && aggregate.InnerException != null)
                ex = aggregate.InnerException;
            if (ex is Jint.Runtime.PromiseRejectedException rejected)
            {
                var value = rejected.RejectedValue;
                try
                {
                    if (value != null && !value.IsUndefined() && !value.IsNull())
                    {
                        if (value.IsObject())
                        {
                            var flag = value.AsObject().Get("declined");
                            declined = flag.IsBoolean() && flag.AsBoolean();
                            var jsMessage = value.AsObject().Get("message");
                            if (jsMessage != null && !jsMessage.IsUndefined() && !jsMessage.IsNull())
                                return jsMessage.ToString();
                        }
                        var text = value.ToString();
                        if (!string.IsNullOrWhiteSpace(text))
                            return text;
                    }
                }
                catch (Exception readError)
                {
                    return "Could not read the script error: " + readError.Message;
                }
            }
            var type = ex.GetType().Name;
            var message = ex.Message ?? "";
            if (message.Length > 1500)
                message = message.Substring(0, 1500) + "…";
            return message.IndexOf(type, StringComparison.OrdinalIgnoreCase) >= 0 ? message : type + ": " + message;
        }

        private sealed class ToolMeta
        {
            public ToolMeta(McpToolDefinition definition)
            {
                Definition = definition;
                Name = definition.Name ?? "";
                Description = definition.Description ?? "";
                Key = NameKey(Name);
                LowerDescription = Description.ToLowerInvariant();
                var properties = definition.InputSchema?["properties"] as JObject;
                var props = properties == null ? "" : string.Join(" ", properties.Properties().Select(p => p.Name));
                Haystack = (Name + " " + Description + " " + props).ToLowerInvariant();
            }

            public McpToolDefinition Definition { get; }
            public string Name { get; }
            public string Description { get; }
            public string Key { get; }
            public string LowerDescription { get; }
            private string _parameters;
            public string Parameters => _parameters ??= BuildParameters(Definition);
            public string Signature => Name + "(" + Parameters + "): Promise<unknown>";
            public string Haystack { get; }
        }

        private static string NameKey(string name) =>
            name.Replace("_", "").Replace("-", "").Replace(" ", "").ToLowerInvariant();

        private static string Summarize(string text)
        {
            var one = (text ?? "").Replace('\r', ' ').Replace('\n', ' ');
            while (one.IndexOf("  ", StringComparison.Ordinal) >= 0)
                one = one.Replace("  ", " ");
            one = one.Trim();
            return one.Length <= 180 ? one : one.Substring(0, 180) + "…";
        }

        private string SearchJson(IReadOnlyList<ToolMeta> catalog, string query, double limit)
        {
            var max = limit > 0 ? (int)Math.Min(MaxSearchLimit, Math.Ceiling(limit)) : Math.Max(1, Math.Min(MaxSearchLimit, _options.SearchLimit));
            var text = (query ?? "").Trim();
            var key = NameKey(text);
            var terms = text.ToLowerInvariant().Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
            IEnumerable<ToolMeta> matches;
            if (terms.Length == 0)
            {
                matches = catalog.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase);
            }
            else
            {
                matches = catalog.Select(m => new
                {
                    Meta = m,
                    Exact = string.Equals(m.Name, text, StringComparison.Ordinal),
                    SameName = key.Length > 0 && m.Key == key,
                    Matched = terms.Count(t => m.Haystack.IndexOf(t, StringComparison.Ordinal) >= 0),
                    Score = terms.Sum(t =>
                        (m.Name.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0 ? 8 : 0)
                        + (m.LowerDescription.IndexOf(t, StringComparison.Ordinal) >= 0 ? 3 : 0)
                        + (m.Haystack.IndexOf(t, StringComparison.Ordinal) >= 0 ? 1 : 0)),
                })
                .Where(x => x.SameName || x.Score > 0)
                .OrderByDescending(x => x.Exact)
                .ThenByDescending(x => x.SameName)
                .ThenByDescending(x => x.Matched)
                .ThenByDescending(x => x.Score)
                .ThenBy(x => x.Meta.Name, StringComparer.OrdinalIgnoreCase)
                .Select(x => x.Meta);
            }
            var array = new JArray();
            foreach (var tool in matches.Take(max))
            {
                var args = tool.Parameters;
                array.Add(new JObject
                {
                    ["name"] = tool.Name,
                    ["args"] = args.Length <= 240 ? args : args.Substring(0, 240) + "…",
                    ["summary"] = Summarize(tool.Description),
                    ["readOnly"] = tool.Definition.ReadOnly,
                });
            }
            return array.ToString(Formatting.None);
        }

        private static string DescribeJson(IReadOnlyList<ToolMeta> catalog, string name)
        {
            var meta = catalog.FirstOrDefault(m => m.Name == name)
                ?? catalog.FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase));
            if (meta == null)
                return "null";
            var json = new JObject
            {
                ["name"] = meta.Name,
                ["description"] = meta.Description,
                ["readOnly"] = meta.Definition.ReadOnly,
                ["signature"] = meta.Signature,
                ["inputSchema"] = meta.Definition.InputSchema != null ? meta.Definition.InputSchema.DeepClone() : new JObject(),
            };
            return json.ToString(Formatting.None);
        }

        private static string BuildParameters(McpToolDefinition tool)
        {
            var sb = new StringBuilder();
            try
            {
                var schema = tool.InputSchema;
                var properties = schema?["properties"] as JObject;
                var required = new HashSet<string>(StringComparer.Ordinal);
                if (schema?["required"] is JArray req)
                    foreach (var item in req)
                        if (item.Type == JTokenType.String)
                            required.Add((string)item);
                if (properties != null)
                {
                    var first = true;
                    foreach (var prop in properties.Properties())
                    {
                        if (!first) sb.Append(", ");
                        first = false;
                        sb.Append(prop.Name);
                        if (!required.Contains(prop.Name)) sb.Append('?');
                        sb.Append(": ").Append(SchemaType(prop.Value, 0));
                    }
                }
            }
            catch (Exception)
            {
                sb.Append("...");
            }
            return sb.ToString();
        }

        private static string SchemaType(JToken token, int depth)
        {
            if (token == null || depth > 5) return "unknown";
            if (token.Type == JTokenType.String) return "unknown";
            if (token is JArray array) return "unknown";
            var o = token as JObject;
            if (o == null) return "unknown";
            if (o["type"] is JArray types)
                return string.Join(" | ", types.Take(6).Select(t => (string)t == "integer" ? "number" : (string)t));
            var type = (string)o["type"];
            JArray enumeration = o["enum"] as JArray;
            if (enumeration != null && enumeration.Count > 0 && enumeration.Count <= 8)
                return string.Join(" | ", enumeration.Select(v => v.Type == JTokenType.String ? JsonConvert.SerializeObject((string)v) : v.ToString(Formatting.None)));
            if (type == "string") return "string";
            if (type == "integer" || type == "number") return "number";
            if (type == "boolean") return "boolean";
            if (type == "null") return "null";
            if (type == "array")
            {
                var items = o["items"];
                return "Array<" + (items != null ? SchemaType(items, depth + 1) : "unknown") + ">";
            }
            if (type == "object" || o["properties"] is JObject)
            {
                var props = o["properties"] as JObject;
                if (props == null || props.Count == 0) return "Record<string, unknown>";
                var required = new HashSet<string>(StringComparer.Ordinal);
                if (o["required"] is JArray req)
                    foreach (var item in req)
                        if (item.Type == JTokenType.String)
                            required.Add((string)item);
                var parts = new List<string>();
                foreach (var prop in props.Properties().Take(40))
                    parts.Add(prop.Name + (required.Contains(prop.Name) ? "" : "?") + ": " + SchemaType(prop.Value, depth + 1));
                if (props.Count > 40) parts.Add("...");
                var text = "{ " + string.Join("; ", parts) + " }";
                return text.Length <= 1200 ? text : text.Substring(0, 1200) + "… }";
            }
            if (o["anyOf"] is JArray anyOf && anyOf.Count > 0)
                return string.Join(" | ", anyOf.Take(6).Select(x => SchemaType(x, depth + 1)));
            if (o["oneOf"] is JArray oneOf && oneOf.Count > 0)
                return string.Join(" | ", oneOf.Take(6).Select(x => SchemaType(x, depth + 1)));
            return "unknown";
        }
    }
}
