# Code Mode

Code Mode is an optional tool-provider wrapper for large tool catalogs. Instead of sending every tool definition to the model, it exposes two tools:

- `search` — discover tools and read their descriptions, signatures and input schemas without loading the full catalog into the context window;
- `execute` — run a JavaScript async arrow function that calls the wrapped tools and returns only the final, compact result.

Both tools accept an async arrow function, an expression, or an async function body with a return statement. The gateway parses the input before evaluation and never retries a failing script automatically. Each invocation has fresh JavaScript variables. In execute, `tools.search({query, limit})` and `tools.describe(names)` also work through `tools.call('search', {query, limit})` and `tools.call('describe', {names})`. Each helper is available only if a visible host tool does not already own that name. The canonical discovery helpers are `search(query, limit)` and `describe(name)`.

`NetIntelligentChat.Parquet` is an optional package for typed result tables. It reads only the requested columns in intersecting row groups. `DataSetStore.PageFactory` lets a host back a set with an `IDataSetPages` implementation. `ReadPage` and `RowCount` use this storage directly. The first consumer of the mutable `Rows` list materializes the full table and releases the page source. The Core and Sources packages do not require Parquet.

`ParquetTable.ShouldStore(setting, rowCount)` selects Parquet starting at one complete row group (1,024 rows) in auto mode. Hosts can force it for nonempty tables with `true` or `1`, and disable it with `false` or `0`. `ParquetTable.Scan` reads selected columns one row group at a time. An `IDataSetPages` provider can implement `IDataSetScan` to push an initial chain of `where`, `whereAny`, `select` and an optional final `group` through `DataSetOps.Query`. Later steps operate on the result. Counts without filters or grouping keys require no cell values. Group state grows with the number of keys, and exact distinct counts retain distinct values. Full-table operations such as sorting the original set still materialize `Rows`.

The gateway sits between the model and the existing `IMcpToolProvider`:

```
LLM / external MCP client
        │
        ├── search(code)      ──► Code Mode Gateway ──► tool catalog (metadata only)
        └── execute(code)     ──► Code Mode Gateway ──► the same IMcpToolProvider
                                                       (ToolSet / RevitTools / …)
```

## Using it

For a WPF host, call `UseCodeMode()` once on the builder. The built-in agent gets one gateway per conversation, covering the application and all enabled modules, including tools added later or discovered when MCP servers start. The host retains its original tools for the external MCP endpoint and ACP engines.

```csharp
var host = new ChatHostBuilder(profile, dispatcher)
    .Tools(services => new MyTools(services))
    .StandardModules()
    .UseCodeMode()
    .Build();
```

For a standalone catalog, use the extension method from `NetIntelligentChat.Core.Tools`. The agent manages initialization and disposal when you pass the gateway to it. For a custom transport, manage the lifetime directly.

```csharp
using var gateway = provider.UseCodeMode(new CodeModeOptions
{
    MaxToolCalls = 32,
    MaxResultChars = 16000,
});
await gateway.InitializeAsync(cancellation);
```

A wrapped `IToolSession` is initialized and disposed by the gateway. Plain providers remain caller-owned. A composite owns only its explicitly supplied `owned` providers. The existing `new CodeModeToolProvider(provider, options)` constructor is also supported. Apply one gateway per catalog.

## JavaScript API

Pass JavaScript in the `code` argument. Use `column` in filter conditions and aggregates. `field` is an alias. Conflicting values are rejected.

### `search`

Inside the function:

- `search(query, limit?)` returns ranked matches `[{ name, args, summary, readOnly }]` (default 20, maximum 100). Exact names rank first, followed by equivalent names ignoring case, spaces, hyphens and underscores. An empty query lists tools alphabetically. `args` previews the argument object fields, marks optional fields with `?` and uses `…` after 240 characters. Use the full schema for constraints and defaults.
- `describe(name)` returns `{ name, description, readOnly, signature, inputSchema }` or `null`.
- `describe(['first', 'second'])` returns up to 100 full descriptions in request order, including `null` for unavailable tools. Both helpers work inside `execute` too. If you already know the name and arguments, call the tool directly in `execute`.

```js
async () => {
  const matches = search("note");
  return matches.map(m => m.name);
}
```

`signature` is a compact TypeScript-like rendering of the input schema, for example `add_note(text: string): Promise<unknown>`.

### `execute`

Inside the function:

- `await tools.<toolName>(argsObject)` calls an available tool (discovered with `search`);
- `await tools.call(name, argsObject)` is the generic form; a wrapped tool named `call` is still callable through `tools.call('call', argsObject)` (the helper name itself is reserved on the `tools` object);
- `search(...)` and `describe(...)` are available for discovery.

Upstream calls are **serialized** by the gateway: only one wrapped tool call runs at a time, even when a script uses `Promise.all`, so host tools that are not thread-safe (and confirmation cards) are not called concurrently. Always `await` tool calls. If a script returns or throws while a call is still pending, the gateway cancels it through a linked cancellation token and waits for every started call to settle before returning `execute`; an un-awaited call therefore cannot keep running or finish after the tool result has been delivered.

Tool results that are JSON text are parsed into JavaScript values; other text is returned as a string. Tool errors and refused confirmations reject the promise with `Error` (with `err.declined` set for a refusal). An uncaught refusal retains its declined status in the chat. Catch errors only when the script can recover. Catalog failures are reported separately from an empty catalog.

```js
async () => {
  const matches = search("note", 5);
  return matches.map(({name, args}) => ({name, args}));
}
```

Only the final return value is sent back to the model: strings are returned as-is, other values are JSON-serialized. Keep the result compact. Images from wrapped tool results are attached to the final `execute` result (up to `MaxImages`).

### Waiting inside execute

Use `await sleep(ms)` for a short delay, or poll a **read** until it returns a truthy value. Both helpers are available only inside `execute`. They leave the UI thread and the upstream tool semaphore free.

```js
async () => {
  await sleep(100);
  return await waitFor(async () => {
    const job = await tools.get_status({id: "example"});
    return job.ready && job;
  }, {interval: 1000, timeout: 30000});
}
```

The first check runs immediately. Checks run sequentially and consume the usual tool budget. Errors and refusals propagate immediately. A timeout stops polling and rejects the promise. An in-flight check is allowed to settle, so a slow tool can finish after the deadline. Never poll writes. Stop cancels pending delays.

All durations are integer milliseconds. A single sleep accepts 1–30,000. The interval accepts 250–30,000 (default 1,000), and timeout accepts 1–60,000 (default 30,000). Each script can schedule up to 256 delays totalling 60,000 ms, including concurrent sleeps and polling delays. The external HTTP server serializes whole calls. Another tool call can receive busy error `-32002` after five seconds by default. Keep external waits short and avoid waiting for a second call to the same endpoint.

JSON integer tokens outside the safe JavaScript range (±9,007,199,254,740,991) reach scripts as exact decimal strings. Pass IDs back unchanged. Dataset filters, sorting, minimum and maximum compare Int64 values and integer strings without rounding to double.

## Access mode and permissions

Every call made inside a script goes through the original `IMcpToolProvider.CallAsync` with the same `CancellationToken`. Therefore:

- Read only mode hides write tools from `search`/`execute` and refuses them exactly as for direct calls;
- write confirmations still open the normal confirmation card; the script waits for the answer (up to `ToolAwaitTimeout`);
- file policy, result sets, logging, `AlwaysConfirmed` rules and host-specific safety checks are unchanged;
- the gateway does not cache tool results between calls.

## Sandbox and limits

Scripts run in a fresh in-process Jint interpreter per call (`ExperimentalFeature.TaskInterop`). The host exposes only JSON strings/promises and the bound tool functions; no .NET objects or assemblies are passed to JavaScript.

- `eval`/`new Function` string compilation is disabled (`StringCompilationAllowed = false`);
- there is no filesystem, network, environment, process or CLR API inside the sandbox;
- `MaxStatements`, `MemoryLimitBytes`, `MaxRecursionDepth`, `MaxArraySize`, `RegexTimeout` and `PromiseTimeout` (`ToolAwaitTimeout`) bound execution. There is no wall-clock script timeout: Jint counts time spent waiting for a confirmation, so a slow confirmation must not fail an already-applied write; busy loops are stopped by `MaxStatements`, regexes by `RegexTimeout`;
- `MaxStringLength` guards `repeat`, `padStart` and `padEnd` before those allocations; it does not cover every way a script can allocate (for example `Array.fill(...).join('')`, `concat`, `replace` expansion or `JSON.stringify` can overshoot). Jint's `MemoryLimitBytes` is **best effort**: the constraint is checked after an allocation, so a single huge allocation can transiently exceed the limit before the script is stopped. Do not rely on it as an operating-system memory quota; on hosts with little free memory (or for untrusted scripts) run them in a separate process;
- `MaxToolCalls` limits upstream calls per script; `MaxToolResultChars` rejects oversized intermediate results before parsing. Request fewer fields or a smaller page. `MaxResultChars` rejects oversized structured output from either function and marks truncated final strings. A write may have already completed when a limit is reached. Verify the outcome before retrying;
- `.NET` host code and the tools themselves are not a security boundary: connect only trusted tool providers, and never put secrets into tool results. Code Mode restricts what generated JavaScript can reach, not what a trusted upstream tool can do.

## Codex over ACP

The Codex profile forwards the session bridge as `nic_<ToolServerName>`, for example `nic_pilot`. Codex ACP skips a forwarded server when the user's configuration already contains its name, even if that entry is disabled. Keep the `nic_` name free for the session bridge. The external HTTP MCP server and other ACP profiles keep their original names.

## OpenCode over ACP

Hosts exposing their own Code Mode gateway to external engines should set `ChatProfile.ProvidesExternalCodeMode = true`. This disables OpenCode's second script interpreter for that server. The agent calls the prefixed MCP tools directly, with the host's JavaScript helpers and permission rules. Other hosts retain the default OpenCode runtime. A user-supplied OpenCode configuration overlay still applies last.

## Notes for agents

`CodeModeToolProvider` implements `IPromptNoteSource` and `IToolDescriber`:

- the prompt note tells the built-in agent that only `search`/`execute` are directly exposed and that tool names from the host prompt must be called as `tools.<name>(args)` inside `execute`;
- the chat window labels a call with the tools the script calls or with what it searches for; names the script computes at run time are not shown;
- `tools/list` on a directly wrapped provider shows only the two gateway tools. The builder setting affects only the built-in agent;
- tool descriptions explain the JavaScript helpers, error semantics, access preservation and limits.

## Dependencies

The gateway uses [Jint](https://github.com/sebastienros/jint) 4.x (`netstandard2.0`). `NetIntelligentChat.Core` references Jint; `NetIntelligentChat.Sources` declares Jint as a package dependency (with its `Acornima` dependency) so plug-in hosts that compile the chat as sources receive it automatically; hosts still supply `Newtonsoft.Json` as before. A host that ships a single assembly and wants no extra DLL files next to it must embed Jint and Acornima the same way it embeds `Newtonsoft.Json`.
