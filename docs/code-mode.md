# Code Mode

Code Mode is an optional tool-provider wrapper for large tool catalogs. Instead of sending every tool definition to the model, it exposes two tools:

- `search` — discover tools and read their descriptions, signatures and input schemas without loading the full catalog into the context window;
- `execute` — run a JavaScript async arrow function that calls the wrapped tools and returns only the final, compact result.

The gateway sits between the model and the existing `IMcpToolProvider`:

```
LLM / external MCP client
        │
        ├── search(code)      ──► Code Mode Gateway ──► tool catalog (metadata only)
        └── execute(code)     ──► Code Mode Gateway ──► the same IMcpToolProvider
                                                       (ToolSet / RevitTools / …)
```

## Using it

Wrap any existing provider with `CodeModeToolProvider`:

```csharp
var appTools = new ToolSet(services.Mode, services.Confirmations, services.Log)
    .Read("get_time", "Current time", ToolArgs.Schema(new JObject()), ...)
    .Write("set_note", "Adds a note", ToolArgs.Schema(...), args => new ConfirmationRequest { ... }, ...);

var provider = new CodeModeToolProvider(appTools, new CodeModeOptions
{
    SearchToolName = "search",
    ExecuteToolName = "execute",
    MaxToolCalls = 100,
    MaxStatements = 200000,
});

var host = new ChatHostBuilder(profile, dispatcher)
    .Tools(services => provider)
    .StandardModules()
    .Build();
```

The same provider works for the built-in agent (which also reads `PromptNotes`) and for the External MCP endpoint (which exposes only `search` and `execute` in `tools/list`).

## JavaScript API

Both tools accept an async arrow function in the `code` argument.

### `search`

Inside the function:

- `search(query, limit?)` returns up to `limit` ranked matches `[{ name, summary, readOnly }]` (default 20, maximum 100); an empty query lists all tools alphabetically;
- `describe(name)` returns `{ name, description, readOnly, signature, inputSchema }` or `null`.

```js
async () => {
  const matches = search("create walls");
  return matches.map(m => m.name);
}
```

`signature` is a compact TypeScript-like rendering of the input schema, for example `create_walls(walls: Array<{ ... }>, dryRun?: boolean): Promise<unknown>`.

### `execute`

Inside the function:

- `await tools.<toolName>(argsObject)` calls an available tool (discovered with `search`);
- `await tools.call(name, argsObject)` is the generic form; a wrapped tool named `call` is still callable through `tools.call('call', argsObject)` (the helper name itself is reserved on the `tools` object);
- `search(...)` and `describe(...)` are available for discovery.

Upstream calls are **serialized** by the gateway: only one wrapped tool call runs at a time, even when a script uses `Promise.all`, so host tools that are not thread-safe (and confirmation cards) are not called concurrently. Always `await` tool calls. If a script returns or throws while a call is still pending, the gateway cancels it through a linked cancellation token and waits for every started call to settle before returning `execute`; an un-awaited call therefore cannot keep running or finish after the tool result has been delivered.

Tool results that are JSON text are parsed into JavaScript values; other text is returned as a string. Tool errors and refused confirmations reject the promise with `Error` (with `err.declined` set for a refusal). Catch errors only when the script can recover; otherwise let the error surface.

```js
async () => {
  const levels = await tools.list_levels({});
  const walls = await tools.query_elements({ categories: ["Walls"], limit: 200 });
  return { levels: levels.total, walls: walls.total };
}
```

Only the final return value is sent back to the model: strings are returned as-is, other values are JSON-serialized. Keep the result compact. Images from wrapped tool results are attached to the final `execute` result (up to `MaxImages`).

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
- `MaxToolCalls` limits upstream calls per script; `MaxToolResultChars` and `MaxResultChars` truncate oversized tool results and final output with an explicit marker;
- `.NET` host code and the tools themselves are not a security boundary: connect only trusted tool providers, and never put secrets into tool results. Code Mode restricts what generated JavaScript can reach, not what a trusted upstream tool can do.

## Notes for agents

`CodeModeToolProvider` implements `IPromptNoteSource` and `IToolDescriber`:

- the prompt note tells the built-in agent that only `search`/`execute` are directly exposed and that tool names from the host prompt must be called as `tools.<name>(args)` inside `execute`;
- `tools/list` shows only the two gateway tools, including for external MCP clients;
- tool descriptions explain the JavaScript helpers, error semantics, access preservation and limits.

## Dependencies

The gateway uses [Jint](https://github.com/sebastienros/jint) 4.x (`netstandard2.0`). `NetIntelligentChat.Core` references Jint; `NetIntelligentChat.Sources` declares Jint as a package dependency (with its `Acornima` dependency) so plug-in hosts that compile the chat as sources receive it automatically; hosts still supply `Newtonsoft.Json` as before. A host that ships a single assembly and wants no extra DLL files next to it must embed Jint and Acornima the same way it embeds `Newtonsoft.Json`.
