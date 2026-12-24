# Testing

## Unit tests

```powershell
dotnet test tests/NetIntelligentChat.Core.Tests -c Release
```

They run on `net8.0`, on Linux and on Windows, without an application and without a network. They cover Code Mode (`CodeModeTests`: search/describe, async execute and JSON results, confirmation and decline preservation, read-only hiding, sandbox isolation, call/result budgets, images and MCP server exposure), the access modes, reasoning effort (including the retry without effort when a provider refuses it), the choice of the language and the translation tables (`AccessAndEffortTests`, `LocalizationTests`, including guards against corrupted table values: question marks or replacement characters the English text does not have and missing letters of the language's script), `TextHygieneTests` scans the repository's text files for control characters, U+FFFD and invalid UTF-8, JSON-RPC, the MCP server (including the loopback HTTP endpoint: protocol, batches, `tools.listChanged` false, chunked and `Expect: 100-continue` requests, framing, UTF-8 and duplicate-header checks, host and origin checks, serialized tool calls with a queued-call busy error, cancellation on a socket error and serving a half-closed client, the 16-connection limit and rejection cap, cancellation of a pending write when the server stops, settings normalization and the lifecycle in `ExternalMcpTests`), the built-in agent with a fake HTTP, a session with an ACP engine (the fake engine `NetIntelligentChat.FakeEngine`), the settings and the encryption, the history, files and the network, MCP extensions, the prompts, and the host API: the profile, `ToolSet`, the first-run settings and the modules (`HostApiTests`).

Check that everything builds without the external engines:

```powershell
dotnet build src/NetIntelligentChat.Demo -c Release -p:NicWithExternalEngines=false -warnaserror
```

## Live checks of the agent catalog

Unit tests use a fake engine; they cannot tell that a real program changed its sign-in methods or opens a session without a sign-in. `tools/CliLive` is a console program on the chat's own code (launcher, probe, sign-in, `AcpAgentConnection`, MCP client), so what it shows is what the chat would do:

- `CliLive list` shows every catalog entry and whether the program is found; `CliLive probe <id|all>` runs the check of the settings window (handshake, test session, test message);
- `CliLive install <id> [--yes]` shows what the Install button would do (a command, a download, a script) and, with `--yes`, does it (npm into the private prefix, archives into `engines\bin` under `--data`; Cursor, Junie and Vibe use the vendors' installers in the user's profile); `CliLive signin <id> [--run]` shows which sign-in the chat would pick and the exact console command, and starts the console only with `--run`;
- `CliLive chat <id> "prompt" --bridge nic-bridge.exe --allow` runs a whole turn with two sample tools of the application served over the bridge, so a tool call can be seen going out and coming back;
- `CliLive mcp stdio <command> [args]` and `CliLive mcp http <url> [--header N=V] [--call tool --json {…}]` connect an MCP server the way the MCP module does.

## Does a model act on a knowledge base?

`tools/KnowledgeLive` runs the behaviour tests of the [EzRag](https://github.com/mahach666/EzRag) repository (`tests/behavior`: a made-up company whose rules, codes and numbers exist only in documents of every format) with the chat's own engine, without the window: the built-in agent, the extension client and the "Add a knowledge base" setup (`KnowledgeBaseSetup`) are the code the chat uses, and the system prompt is `ChatPrompts.System` with the extension block, so it shows whether the chat's own wording makes the model look into the library before it acts. The application tools of the tests are in-process stand-ins that only record the call.

```
set EZRAG_KEY=<access key of the EzRag server>
set MODEL_KEY=<key of the model provider>
dotnet run --project tools/KnowledgeLive -f net8.0 -- --cases <EzRag>/tests/behavior/cases.json --base-url https://api.provider/v1 --model <model> --api-key-env MODEL_KEY --ezrag http://localhost:8765 --conditions baseline,rag-ref --out runs
python <EzRag>/scripts/behavior_eval.py report runs
```

Keys come only from environment variables. A condition named `baseline` runs without the knowledge base, any other name runs with it. The transcripts have the schema of the Python runner of EzRag, so `behavior_eval.py report` scores both in one table.

`tools/cli-live` has the PowerShell scripts for a Windows PC (inventory, `npm install -g` of the npm CLIs, probe of everything installed) and `acp-probe.mjs`, which speaks ACP without any chat code. Sign-in always stays with the person: no script signs in to an account.

## Package consumers

`tests/PackageConsumer` holds two tiny projects that use the NuGet packages the way a stranger would: they restore `NetIntelligentChat.Wpf` (and, through it, `NetIntelligentChat.Core`) or `NetIntelligentChat.Sources` from a folder with freshly packed files and build. The CI step "Build the package consumers" runs them after `dotnet pack` and checks that the sources consumer ends with no chat library next to it. On Windows the binary consumer is built for both `net48` and `net8.0-windows`.

## UI snapshots

`tests/NetIntelligentChat.UiPreview` builds the windows on the demo application and draws them to PNG (light and dark theme: the empty screen, a conversation, the model picker, the settings, a narrow window). It runs on Windows in CI: a style or window-building error gives a non-zero exit code. On top of that it builds the **Mode** list and the model window (`picker-switches`: looking around changes nothing, another provider goes on with the conversation, another engine starts a new chat; `menu-clicks`: the press that closed a menu does not open it again, and after a choice the focus is in the input box), the windows in every interface language, the switch of the language in an open chat (`language-switch`: the conversation and the typed text must survive) and checks that in Russian no window shows an English phrase that is not sample data (`Untranslated.cs`: a walk over the logical and visual tree, popups, tooltips and `AutomationProperties.Name`). The `external-mcp` scenario turns the chat host's external MCP endpoint on and off through `ApplySettings`, calls a read tool with the chat's own `McpClient`, checks that write tools stay hidden in Read only mode and that the next host starts the server from the saved setting. The snapshots are in the `ui-preview` artifact and in the step log (`##PNG-BEGIN … ##PNG-END`, base64), so they can be read without downloading.

## UI automation

The window elements expose AutomationIds with the host's prefix (`ChatProfile.AutomationPrefix`, `NetChat` by default): `…Input`, `…Send`, `…Stop`, `…New`, `…Settings`, `…Mode` (the mode button; the list items `…ModeRead`, `…ModeWrite`, `…ModeAuto` appear after it is pressed, so a click takes two steps), `…EngineLimits` (an external engine), `…Approve`, `…Reject`, `…Sidebar`, `…List`, `…Model` (the button of the model window; in the window `…Provider` for the providers and programs, `…ModelSearch`, `…ModelItem`, `…RefreshModels`, `…Effort` for the automatic effort and `…Effort` with the level, for example `…Efforthigh`) and others. The tab strip of the settings window exposes the content of the selected tab to UI Automation (the template's ContentPresenter is named `PART_SelectedContentHost`). The full list is in `src/NetIntelligentChat.Wpf/UiIds.cs`; changing the ids breaks the hosts' automated tests.
