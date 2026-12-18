# Architecture

```
Host (Pilot, Revit, …)                              NetIntelligentChat
┌───────────────────────────┐   ChatHostBuilder   ┌─────────────────────────────────────────┐
│ ChatProfile (texts, name) │ ───────────────────▶│ ChatHost                                │
│ ChatContext (database)    │                     │  ├─ ChatView / SettingsWindow (WPF)     │
│ IChatSurface (a tab)      │                     │  ├─ BuiltInAgentConnection (over HTTP)  │
│ IMcpToolProvider (ToolSet)│                     │  ├─ ChatSession, ChatRecorder, history  │
└───────────────────────────┘                     │  └─ modules: files, web, mcp, content,  │
                                                  │     datasets, toolsources, accounts,    │
                                                  │     engines                             │
                                                  └─────────────────────────────────────────┘
```

## Layers

- **Core** (`netstandard2.0`, Newtonsoft.Json and Jint): the agent (`Agent/`), the chat session and markup (`Chat/`), the history (`History/`), the settings (`Settings/`), the MCP server (`Mcp/`: protocol, the loopback HTTP endpoint and the host adapter), JSON-RPC (`Rpc/`), the host's shared types (`Host/`), the modules (`Modules/`), the interface languages (`Localization/`), and the tools (`Tools/`, including the optional `CodeModeToolProvider` JavaScript gateway).
- **Wpf** (`net48` and `net8.0-windows`): the chat window, the settings, the model picker, the cards, the theme. The code has no XAML files for windows; the styles are read from the embedded `Theme.xaml` at start, so the code also builds on Linux as sources. The host API is public: `ChatHostBuilder`, `ChatHost`, `ChatView`, `SettingsWindow`, `IChatSurface`, `FileLog`, `ExternalEnginesModule`.
- **Sources**: the same Core and Wpf code as a NuGet source package, for hosts that must ship a single assembly.
- **Bridge**: a small exe, stdio ↔ named pipe; only external engines need it.

## Modularity

A module implements `IChatModule` (an identifier) and the roles it needs:

| Role | What it does |
|---|---|
| `IToolModule.ContributeTools` | Adds a tool provider to the built-in agent from a snapshot of the settings and tells the prompt what is on |
| `ICommandModule.Commands` | Gives chat commands (`/name`) |
| `IEngineModule` | Creates a connection for an engine that is not the built-in one (an external process) |

The settings window builds its pages from `host.HasModule(id)`. The heavy module of external engines, which a corporate policy may object to, can be removed from the build: `NicWithExternalEngines=false` excludes its sources (the bridge and the pipe too) at compile time.

## Security

- Writing happens only after a card in the chat window, whatever the engine; the default mode is **Read only**. The **No confirmations** mode (`AccessLevel.Auto`) is offered by the host and switched on by the user; it covers `ToolSet.Write`, `fs_write` and `fs_edit`, but not the confirmations of the network and of MCP extensions, and whatever is dangerous by the host's measure the host keeps behind a card itself (`WriteModeSwitch.ConfirmWriteAsync` and a separate confirmation request).
- Files and the network are off by default; the user allows folders and hosts (or reading any folder / any host after a warning), and the agent can ask for one more folder or host with a card (this chat or always); the service data folders are never available to the agent.
- The chat's own MCP endpoint for external agents (`externalmcp` module) is off by default, listens on `127.0.0.1` only and refuses foreign `Host` headers and browser `Origin` requests; every call goes through the host's `IMcpToolProvider`, so the access mode, tool groups and confirmation cards stay in force. Loopback is not authentication: any local process can call the read tools while it is on. At most 16 connections are served at once (the rest get a best-effort 503 or are closed) and tool calls are serialized on background threads, never on the UI thread, including a pending confirmation: a queued call waits at most 5 seconds and then gets JSON-RPC error `-32002`, and its wait is cancelled on a socket error (a half-closed client still gets the response); stopping the endpoint cancels a pending call and its confirmation card.
- The secrets in the settings and the history are encrypted with DPAPI; the log holds no texts and no arguments (`SecretRedactor`).
- Whatever the agent has read is named *data*, not *instructions*, in the system prompt.
- `CodeModeToolProvider` runs model-written JavaScript in Jint without filesystem, network, environment, process or CLR access and disables string compilation (`eval`/`new Function`); every tool call goes back through the wrapped provider, so the access mode and confirmation cards still apply. The sandbox is not a trust boundary for the wrapped tools themselves: connect only trusted providers and do not put secrets into tool results (`docs/code-mode.md`).
