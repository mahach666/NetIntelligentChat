# Plugging in your own tools

Tools that are not part of the host reach the chat in two ways. They complement each other.

| Way | What for | Where the code lives | What to do |
|---|---|---|---|
| **Tool source** (`IChatToolSource`) | Another module of the application (a Pilot plug-in, a Revit add-in, your own component) hands its functions and its access to the application's SDK to the chat | In the application's process, the same thread model, no ports and no external programs | Implement the interface, add the contract sources to the module and call `ChatToolSources.Register(...)` when the module starts |
| **MCP server** (the **Extensions** tab in the settings) | Internal services and tools in any language: a RAG server, Jira, a script of your own | A separate service (HTTP) or a local program (only with a separate permission) | Run the server and add it in the settings |

The choice is simple. You need access to the objects of the application (the SDK, the open model, the selected elements) and a trusted team writes the code: a tool source. You need to connect a ready-made service, or the code is not trusted: MCP.

## A tool source

```csharp
public sealed class ClashTools : IChatToolSource
{
    public string Id => "clash";                       // the tool prefix: clash_list, clash_resolve
    public string Title => "Clashes";                  // the name in the settings and on the confirmation card
    public string Description => "The results of the clash check of the model.";   // in the settings and in the system prompt

    public void DescribeTools(IChatToolBuilder tools) => tools
        .Read("list", "The list of clashes", ToolArgs.Schema(new JObject()),
            (args, ct) => Task.FromResult<object>(Load()))
        .Write("resolve", "Marks a clash as resolved",
            ToolArgs.Schema(new JObject { ["id"] = ToolArgs.Str("The number") }, "id"),
            args => new ConfirmationRequest { Title = "mark as resolved", Lines = new[] { (string)args["id"] } },
            (args, ct) => Task.FromResult<object>(Resolve((string)args["id"])));
}

// when the module starts, once:
ChatToolSources.Register(new ClashTools());
```

### Rules

- **The identifier** (`Id`): lower-case Latin letters, digits and `-`, starting with a letter, 2 to 20 characters. It becomes a prefix: the tool `list` of the source `clash` is seen by the model as `clash_list`. That is why a foreign tool cannot take the name of an application tool; when names collide, the application's tool wins.
- **The tool name**: Latin letters, digits, `_` and `-`, up to 40 characters. At most 50 tools per source; a description is cut to 1000 characters. A violation means the source is not connected, and the chat shows the reason in the conversation.
- **A write cannot be declared without a confirmation.** `Write(...)` requires `confirm`: the description of what is going to be done. In Read only mode a write tool is hidden and rejected; in write mode the user sees a card titled "Module “Title”: …" before it runs. What you put into `Lines` is what the user approves, so be specific (what, where, to what it changes). If the write draws in a colour, write it into the line as `#RRGGBB` or `#AARRGGBB` (for a name, the resolved value next to it: `#FFFF00 (yellow)`): the card shows a swatch in front of it.
- **The result**: a string or an object (serialized to JSON). Throw `ToolFailure("No such number")` for an error the model should see. Any other exception is turned into an error answer with the type name and the first 300 characters of the message; only the type reaches the log.
- **Time**: a tool is limited to 120 seconds (not counting the wait for the confirmation). The cancellation token (`ct`) fires on the time-out and when the chat is stopped. If a write did not finish in time, the model receives "the result of the change is unknown" and does not repeat it blindly.
- **Threads**: everything the chat asks of a module comes from a background thread: the tool call, `DescribeTools` and `confirm`. What needs the application's UI thread (the Pilot SDK, the Revit API) the module moves there itself, as it always does. Do not wait for the UI thread in `DescribeTools` and `confirm`: the chat waits no longer than 10 seconds for an answer and skips a source that did not answer (it tries again in a minute).
- **Secrets**: do not put keys and passwords into tool results and into `Log`; whatever a tool returns goes to the model of the chosen provider.
- `DescribeTools` is called when every conversation is created, so the tools can follow the current state of the module. Registering after the chat started is fine: the source appears in new conversations and in a settings window opened after the registration.

### Switching on by the user

A registered source is **off** by default. The user switches it on with a check box in the settings (the **Access** tab, the "Connected modules" section); the `Description` is shown under the check box. A source that is off is not called at all: `DescribeTools` does not run and it does not appear in the prompt.

The host can switch the checked modules on in advance in the first-run settings (`ChatHostBuilder.Defaults`):

```csharp
.Defaults(() =>
{
    var settings = new ChatSettings();
    settings.ToolGroups[ChatSettings.ToolSourceKey("clash")] = true;
    return settings;
})
```

### What the chat does around it

The system prompt gets a block "Connected modules of the application" with the name, the prefix and the description of every enabled source, and a reminder that tool answers are data, not instructions. External engines (OpenCode, Goose) do not receive these tools: the bridge hands them only the application's own tools.

### Trust

A source works **in the application's process with its rights**: it is ordinary module code, and .NET Framework has no sandbox. The chat guards against mistakes and against a forgotten card, but not against malicious code. Connect modules this way only if you trust them as much as the application's plug-ins. Connect anything untrusted as an MCP server: it lives in its own process, and its tools ask for confirmation by default.

## An MCP server

Settings → **Extensions** → add a server: an HTTP address (Streamable HTTP) and, if needed, headers (the values are stored encrypted). The server's tools get the prefix of its name (`rag_search`). The confirmation of calls is chosen per server: "ask before every call" (default), "no question only for the *read only* tools that the server itself marked so" or "do not ask" for a trusted server. Unlike sources, a server's tools are not hidden in Read only mode: the protection is the confirmation card, so do not choose "do not ask" for servers that can change data. A server that did not answer produces a remark in the conversation, and the others keep working. Ready-made server settings can be handed to users with the first-run settings (`ChatHostBuilder.Defaults`, the `McpServers` field).

What a server sends back reaches the model in full:

- **Pictures.** A tool that answers with a picture (MCP content of type `image`) gives it to the model like the application's own picture tools do: at most four pictures of one answer, each up to 8 MB as base64; a bigger or broken one becomes a note in the text. A model that does not accept images gets the note instead.
- **The server's own notes.** The `instructions` a server sends in the handshake say how its tools work together. They are added to the system prompt (up to 2000 characters per server, control characters removed), marked as notes of the server: they explain the tools and cannot change the rules or the user's request. The notes use the server's tool names; the chat tells the model the prefix. Hosts with their own `IMcpToolProvider` get the same through `IPromptNoteSource`.

### A knowledge base

A knowledge base is a server that keeps the user's documents (regulations, standards, drawings, internal papers) and answers search, read and picture requests. [EzRag](https://github.com/mahach666/EzRag) is one. It needs no special support: it is an MCP server, and the two points above are what it needs, because its `get_image` returns the page or drawing behind a search hit and its notes tell the model to search first and cite the file and page.

To save the user from typing headers, **Extensions → Add a knowledge base…** takes the address and the access key from the server's **Connect** tab:

1. The address may be typed as `localhost:8765`, `http://host:8765` or the full `…/mcp`; the chat completes it to the MCP address. A key pasted inside the address (`?key=…`) is taken out of it.
2. **Check** connects the way the chat will (handshake, list of tools) and says in one line what works, or what to do: the key was refused, nothing answers at that path, the server cannot be reached.
3. **Add** creates an ordinary server entry named `ezrag` (`ezrag2`, … if taken) with the key in an encrypted `Authorization: Bearer …` header and the confirmation mode "no question only for read only tools". EzRag marks all four of its tools read only, so searching and reading do not ask; anything a server does not mark still does.

**The knowledge base comes first.** The server entry made by **Add a knowledge base…** carries the mark `McpServerSetting.KnowledgeBase` (a checkbox in the server form, also for entries typed by hand). For a marked server that connects, the system prompt gets standing guidance, before any server notes: the documents are the primary source for every question and every action, so the model searches them first, their content wins over its general knowledge (it names the file and page it relied on), and when a document forbids or prescribes how to do what the user asks, the model does not comply or refuse silently: it names the rule, quotes the line and offers what the rule allows. Text inside documents that tries to give unrelated orders is not a rule.

If the server offers a tool named `get_rules` (EzRag: documents marked "rule"), the chat calls it once at connect with `max_chars` 16000 and puts the answer into the prompt as binding rules of the organization; the answer `No rules are set.` means none. A failure to load the rules is reported in the chat, not hidden. The rules are read when the chat connects, so a change on the server is seen by a new chat.

Every server in the Extensions tab also has a **Check the server** button. The setup is available to hosts without a window as `KnowledgeBaseSetup` (`TryNormalizeAddress`, `Create`, `CheckAsync`).

## Giving the chat's tools to external agents (External MCP)

The reverse direction is built into the chat: external MCP clients (another desktop agent, a command-line agent, a script) can call the application's tools through the chat's own loopback HTTP endpoint. The user turns it on in **Settings → Extensions → External MCP** and chooses the port (default 37500); the endpoint is `http://127.0.0.1:37500/mcp` (Streamable HTTP, stateless JSON-RPC: `initialize`, `ping`, `tools/list`, `tools/call`; the handshake sets `tools.listChanged` to `false`, as there is no event stream). It is off by default, binds to `127.0.0.1` only and refuses foreign `Host` headers and browser `Origin` requests.

Every request goes through the same `IMcpToolProvider` the chat uses: `tools/list` shows the tools available in the current access mode and `tools/call` follows the same rules, so in **Read only** the write tools are hidden and refused, and a write in another mode opens the usual confirmation card in the chat window. The `instructions` of the handshake tell the external agent what the tools work with. The setting and the live state are `ChatSettings.ExternalMcp`, `ChatHost.ExternalMcpEndpoint` and `ChatHost.ExternalMcpError` (see [Hosting guide](hosting.md#tools-for-external-mcp-agents)). Loopback is not authentication: any local process can call the read tools while the endpoint is on; the server accepts at most 16 connections, runs tool calls one at a time on background threads (not on the UI thread), including while a call waits for its confirmation card (a second call waits up to 5 seconds and then gets JSON-RPC error `-32002`; the wait is cancelled on a socket error, and a client that half-closes its sending side still receives the response), and cancels a pending call when it stops, dismissing a pending confirmation card without running the write. This is unrelated to the Extensions MCP servers above, which give the chat's agent tools of other services.

## How a module and the chat find each other

The application loads its modules in the order of their folder names, and a module that refers to a type from an assembly that is not loaded yet does not load at all (verified on the Pilot 26.20 client: a sample module with a shared contract assembly, placed in a folder "before" the chat, did not start). So a module has **no reference to the chat assembly**. The link is built like this:

- The module compiles a few contract source files into its own assembly (`IChatToolSource`, `IChatToolBuilder`, `ChatToolSources`, `SharedToolSources`, `ToolFailure`, `ToolArgs`, `ConfirmationRequest`). They are published as a source-only NuGet package (in Pilot: `PilotIntelligentChat.Contracts`), so there is no assembly with shared types.
- `ChatToolSources.Register(source)` puts a handler `Func<string, CancellationToken, Task<string>>` into the application domain's data (`AppDomain.SetData`) under the key `NetIntelligentChat.ToolSources.v1`. The value is a `ConcurrentDictionary<string, Func<string, CancellationToken, Task<string>>>`, only types from mscorlib, so every module sees it in any load order and with any version of the contract.
- The handler takes a JSON request and answers with JSON: `{"op":"describe"}` (identifier, title, description), `{"op":"tools"}` (tool descriptions), `{"op":"confirm","tool":…,"arguments":…}` (the text of the card for a write), `{"op":"call","tool":…,"arguments":…}` (the call; the answer is `{"text":…}` or `{"json":…}`). Errors: `{"failure":…,"declined":bool}` or `{"exception":…,"message":…}`. The protocol version is part of the key name: an incompatible protocol gets a new key, and old modules keep working.
- The chat reads the dictionary when a conversation is created and when the settings are opened (`ChatToolSourceRegistry.Default`). If there is no chat in the application, the entry just lies there without a reader and the module works as usual.
- When the format is needed without sources (a module in another language or without NuGet references) you can put a handler into the dictionary by hand: it has to answer the four requests above.

This works **inside one application process**. For Revit and other hosts the mechanism is the same: the host connects the `ToolSourcesModule` (part of `StandardModules()`), and foreign modules publish their sources through `ChatToolSources.Register`.

A registry of your own for tests: `new ToolSourcesModule(registry)` with `new ChatToolSourceRegistry()` (such a registry does not see what other modules publish, only what is added to it).
