# Changelog

All notable changes are listed here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), the versions follow [Semantic Versioning](https://semver.org/).

## [Unreleased]

## [0.5.0] - 2026-12-30

### Added

- `ChatHost.SetContext` tells the chat that the application switched to another document or database. The conversation, the running agent and an open settings window stay, so a host no longer has to create the chat anew. `ChatHost.ContextChanged` reports the switch. In a document where the chat is not allowed the next message is refused and a goal pauses; an answer already running is not stopped, so the tools of the host have to check the document themselves.
- `ChatSession.Earlier` and `ChatRecorder.EarlierConversation` for a host with its own window on Core: with `Earlier` set, an agent that does not know the conversation gets the saved text. `ChatView` sets it itself.

### Changed

- A goal goes on when the application switches to another document in which the chat is allowed. Before, it paused.

### Fixed

- **An agent program knows the conversation after a saved chat is opened again.** The chat sends it the saved text (messages, answers and names of the tools called) together with the next message. The same happens after the program was restarted, crashed or updated, and when a chat of another engine is continued, also with the built-in agent. Results of tools are not saved, so the agent reads the data again. Long chats keep the first message and the newest ones, about 100,000 characters (for the built-in agent at most half of its context limit).
- The built-in agent keeps the history of a saved chat when its start fails or is stopped, for example because no model is set. Before, the saved history was replaced with an empty one.

## [0.4.2] - 2026-12-25

### Added

- `ChatProfile.HashNumbersAreIds` for a host that writes element ids as `#392205`: its confirmation cards no longer show a colour swatch in front of an id of six or eight digits. In such a host a colour of decimal digits only is written with its alpha, `#FF000000`. Off by default, so other hosts see no change.

## [0.4.1] - 2026-12-24

### Added

- `IWaitsForUser`: an agent whose start waits for the user tells the chat, and the time limit of the start does not run meanwhile.

### Fixed

- A sign-in that an agent program opens in the browser on the first message has the promised five minutes. Before, the limit of the start (60 seconds) ended it.
- **Stop** and Esc work while an agent program is starting or waiting for its sign-in. Before, they did nothing until the start was over.
- GitHub Copilot CLI is no longer shown as installed when there is only the `copilot` launcher of VS Code (`bin\copilot-shim`), which looks for the program itself.
- When an agent program or an MCP server crashes, the message shows the reason. Before, a long stack below it could push it out.

## [0.4.0] - 2026-12-24

### Added

- **One window under the input box for the provider, the model and the reasoning effort.** The providers and the agent programs found on this computer stand on the left, the models on the right, the effort below; the search goes over all models. Looking at another provider or program changes nothing and starts nothing until a model is picked.
- An external engine is chosen in this window, without the settings. As before, another engine starts a new chat; the window now says so before the choice.
- `ChatSettings.ChooseModel`, `EngineState.EffortFor`, and external engines in `ModelCatalog`.

### Changed

- The window replaces the separate buttons for the engine, its model and the effort. The automation ids changed with it: `…Effort` is now the automatic effort inside the window (a level adds its id), `…Provider` a row of the left column, and `UiIds.EngineModel` is the same as `UiIds.Model`.
- **Enter** in the search picks the first model found; the typed name itself is used when nothing is found or by its own row.
- **Refresh the list** keeps the window open and reports there instead of in the conversation. It works for any provider, not only for the one in use.
- `ModelCatalog.Build` keeps the order of the providers; the one in use comes first only in a search. A provider with neither an address nor models is left out unless it is in use.

### Fixed

- A second click on the button of a list under the input box (the model, the mode, the limits) closes the list. Before, the press closed it and the click opened it again.
- After a choice of a model or a mode the focus is in the input box, so typing goes on there and not into the button.
- Choosing another engine for a conversation opened from the chat list started that engine without the earlier messages while they stayed on the screen. It now starts a new chat, in the settings as well.

## [0.3.1] - 2026-12-23

### Fixed

- Programs installed by npm (Codex, Gemini and others) did not start when the `PATH` of the computer was longer than 8191 characters: `cmd.exe` ignores such a `PATH`, so their batch files did not find `node`. The chat now leaves missing and repeated folders out of a `PATH` close to that limit when it starts, signs in to or installs a program, and when it starts an MCP server.
- The messages of `cmd.exe` in the error of an engine are readable on a Windows whose language is not English.

## [0.3.0] - 2026-12-23

### Added

- The **model** and the **reasoning effort** of an external engine are chosen under the input box. The choice applies to the next answer, the conversation goes on, and it is remembered per engine. The lists show what the engine itself offers; for Claude this includes the Extra high and Maximum efforts.
- The **usage limits** of the account an external engine works with: the button under the input box shows the limit that ends first, its panel shows all of them and when they renew. Works with Claude under a subscription and with ACP engines that announce their quota.
- The **Updates** tab also checks the program of the selected external engine and installs a newer version after a confirmation. The chat's own copy and `claude` are updated from the chat.
- `IEngineControls` for agent connections, `IEngineCatalog` for engine modules, `ChatSettings.EffortId`.

### Changed

- The button with the engine's name shows only the name: the model has a button of its own.
- The **Updates** tab is there with an external engine even when the host has no update check of its own. **Check for updates when the chat opens** (off by default) covers both.

## [0.2.0] - 2026-12-23

### Added

- **`NetIntelligentChat.Contracts`**: a package of C# sources for plug-ins that give their tools to a chat running in the same application. It needs C# 7.3 and Newtonsoft.Json 9.0.1 or later and adds no assembly.
- `HostCalls.RunAsync`: a module's tool can work in the application's context (its own thread, a valid API context) without event handlers of its own. The host offers it with `ChatHostBuilder.ModuleCalls` and an `IHostCallExecutor`, which can also add remarks to the answer. Work that did not get its turn in time never runs, and the model learns that nothing was changed.
- External engines (OpenCode, Goose, Claude and others) get the tools of the connected modules too, with the same access mode and cards. `ChatHostBuilder.EngineTools` lets a host build that set itself.
- The confirmation card of a module can be prepared asynchronously, and `ConfirmationRequest.AlwaysAsk` shows it in the **No confirmations** mode as well.
- The chat says once that a new module offers its tools, and the settings name the assembly a module comes from.
- `ConnectedTools`, `ChatToolSourceRegistry.Entries`, `ChatHost.PrepareConversationAsync`, `ChatSettings.SetToolSource` and `IsToolSourceEnabled(id, publisher)`.

### Changed

- The permission for a module belongs to the assembly it was given for. If another assembly takes the identifier, the module is off until the user switches it on again.
- `ChatToolSources.Register` returns `false` and changes nothing when a module of another assembly already uses the identifier; `Unregister` removes only the module's own source. A module that calls them needs no change; a program that uses the compiled `NetIntelligentChat.Core` has to be rebuilt, because the return type is new. Modules built with the contract of 0.1.x do not check the owner.
- A module that is switched off in the settings loses its tools at once, not with the next conversation.
- The modules are asked in the background: a slow one no longer freezes the window when a conversation starts or the settings open.
- The confirmation card of a module shows up to 20 lines of 200 characters and says how many are left out.
- `IChatToolBuilder` has a second `Write` overload. A class of your own that implements the interface has to add it, and a literal `null` for `confirm` needs a cast.

### Fixed

- Dates in the arguments of every tool, in the answers of a module and in loaded JSON files arrive as they were written. They used to be converted to the local time zone.
- A module that does not name its tools in time is asked again after a minute, not at every conversation.
- A module built against Newtonsoft.Json 13.0.4 works in an application that has loaded 13.0.3.
- A tool of a module that is hidden because the application has a tool with the same name is reported in the chat.

## [0.1.20] - 2026-12-23

### Added

- `AcpConnectionOptions.DescribeTool` and `TakeDeclined`, `McpServer.TakeDeclined`: labels and refusals of the application's tools for the Claude agent.

### Changed

- A Code Mode call is labelled with the tools its script calls (**Script: list_levels, create_level**) or with what it looks for (**Tool search: walls**). The Claude agent showed only `execute` and `search`.

### Fixed

- A change the user declined is shown as declined and not as an error when the agent is Claude.

## [0.1.19] - 2026-12-23

### Added

- **Claude** in the **Agent** list: the chat works through the `claude` program installed on the computer, with the sign-in made in it. The program is started without its own tools and settings and gets only the application's tools; the chat never sees its token. The entry for the Agent SDK adapter stays as **Claude (Agent SDK adapter)**.
- The chat finds the agent programs installed on the computer. They come first in the **Agent** list and are marked there; while no model is set up, the first screen offers them as buttons.
- `IInstalledEngines`: an engine module can tell which programs it has found.
- The chat list opened over the conversation closes with Esc and with a click beside it.
- **Save** in the settings opens the tab with the wrong field and moves the focus to it.

### Changed

- One button shows and hides the chat list. It keeps its icon and its place in every state, so a second click without moving the mouse undoes the first one. The separate button inside the list is gone, and so is `UiIds.SidebarClose`.
- The settings window is laid out anew: one edge for all parts, captions differ from hints, long explanations are shorter and stand next to the control they explain, settings that depend on a switch are disabled with it, rare fields are folded.
- **Test the connection** is shown on the **Model** tab only. **Logs folder** moved to the **General** tab.
- The messages of the settings are the chat's own dialogs instead of system message boxes. Enter means **Cancel** where the answer cannot be undone.
- The arrows in the chat list no longer open every chat on the way: Enter or Space opens the chosen one.
- In a pane narrower than 520 px the conversation and the input box have smaller side margins.

### Fixed

- A program (or Node.js) installed while the application is running is found without restarting the application.
- The template list in the settings stayed empty after a template was chosen. It now shows the template the address belongs to, also for a saved provider.
- The pages of the settings were bold as a whole: they inherited the weight of the selected tab.
- The chat list opened over the conversation came back by itself after the window was made narrow again.
- Fetching the models, testing the connection and checking an MCP server no longer interrupt each other, and a late answer is not shown for another provider.
- The confirmation dialogs belong to the window of a native host instead of opening behind it.

## [0.1.18] - 2026-12-22

### Added

- A button that hides the chat list when it is open over the conversation in a narrow window.
- `ChatHost.SettingsOpen` tells a native host that the settings window is open.

### Changed

- With `ChatHostBuilder.SettingsOwner` the settings window no longer blocks the host application. The chat is covered until the window is closed.
- The settings window has no minimise button: it has no taskbar button, so a minimised window was hard to find.

## [0.1.17] - 2026-12-22

### Added

- Added `ChatHostBuilder.SettingsOwner` for docked views in native applications.
- Optional host update checks and a confirmation dialog in WPF. Hosts choose the source and installer through `ChatHostBuilder.Updates`. Automatic checks require user opt-in.

## [0.1.16] - 2026-12-22

### Added
- Attach files from the picker, a drop, the clipboard or a list of full paths. Use the dedicated path field for long paths on Windows.
- Send text and images to the built-in agent and compatible ACP agents. Source hosts can enable PDF page rendering, text extraction and Windows OCR.
- Run a chat goal for up to five turns with pause, resume and clear controls.
- Configure DeskDive as an optional local MCP server with a confirmation for each call.

### Fixed
- Keep goal control lines out of subsequent ordinary replies from the built-in agent.
- Wait briefly for final error output when an ACP engine disconnects.

## [0.1.15] - 2026-12-22

### Added
- Use cancellable `sleep` and `waitFor` inside Code Mode `execute` with a shared delay budget.
- Set `ChatProfile.ProvidesExternalCodeMode` to avoid a second JavaScript runtime in OpenCode when the host already provides Code Mode.

### Fixed
- Prefix the Codex ACP session bridge with `nic_` so an existing MCP entry with the application name no longer shadows the bridge.
- Preserve wide integer IDs in scripts and exact Int64 comparisons in dataset filters and ordering.
- Scroll new confirmation cards into view after layout and clear the waiting hint after the last decision.

## [0.1.14] - 2026-12-20

### Added
- Parse Code Mode expressions and statement bodies before execution. Support catalog lookup via tools.search and tools.describe when not registered by a host. Allow field as an alias for column in filters and aggregations.
- Add adaptive Parquet storage policy, sequential column projection and streaming filters and aggregations for result sets.
- Support optional paged result storage and an independent `NetIntelligentChat.Parquet` package with typed, projected reads.
- Code Mode search now includes compact argument lists and prioritizes exact names. Both discovery and execution scripts can request multiple schemas with `describe([name1, name2])`.
- `ChatHostBuilder.UseCodeMode()` exposes the complete built-in conversation catalog through two tools. Module order does not affect coverage. A standalone provider can use `provider.UseCodeMode(options)`.

### Fixed
- Accept Code Mode function bodies starting with `const` or `return` before evaluation, without retrying tool calls.
- Release tool change subscriptions when a conversation closes. Preserve extension startup, prompt notes and disposal.
- Report catalog failures and oversized structured results explicitly. Oversized intermediate results reject the call before JavaScript can mistake a partial JSON document for text.
- Preserve the declined confirmation state on uncaught refusals. Use application-independent discovery examples and honor the current confirmation policy.

## [0.1.13] - 2026-12-19

### Added
- **Code Mode gateway (`CodeModeToolProvider`)**: wraps any `IMcpToolProvider` and exposes only two tools, `search` (discover tools, summaries, TypeScript-like signatures and input schemas) and `execute` (run a JavaScript async arrow function calling `await tools.<name>(args)` against the wrapped catalog). Scripts execute in a fresh in-process Jint interpreter (`ExperimentalFeature.TaskInterop`) without filesystem, network, environment, process or CLR access and with string compilation (`eval`/`new Function`) disabled; statement, memory (best effort), recursion, array, regex and result-size limits are configurable in `CodeModeOptions`; there is no wall-clock script timeout (Jint counts confirmation waits), and repeat/pad string guards block common giant allocations before allocation. Upstream calls are serialized one at a time (also under `Promise.all`), and a call that is not awaited is cancelled through a linked token and every started call is awaited before `execute` returns. Every upstream call goes through the wrapped provider with that token, so access mode, confirmation cards, file policy, result sets and logging are preserved; images from wrapped tools are attached to the final execute result. The gateway implements `IPromptNoteSource` and `IToolDescriber`, and external MCP clients see only `search` and `execute` in `tools/list`. `NetIntelligentChat.Core` now references Jint 4.18.2 and `NetIntelligentChat.Sources` carries it as a package dependency. Documentation: `docs/code-mode.md`; tests: `CodeModeTests` (17 cases including sandbox isolation, confirmations, mode/read-only hiding, budgets, un-awaited call cancellation, serialized parallel calls, reserved `call` tool name, string/array allocation guards, images, event forwarding and MCP integration).

## [0.1.12] - 2026-12-19

0.1.11 was never tagged or published: its fix (the blinking dots) is part of this release.

### Added
- **External MCP server** (Settings → Extensions → **External MCP**): an opt-in switch and port expose the application's tools to external MCP agents over a loopback-only HTTP endpoint (`http://127.0.0.1:37500/mcp` by default, Streamable HTTP, POST JSON-RPC). It is **off by default**. The endpoint listens on `127.0.0.1` only and refuses foreign `Host` headers and browser cross-origin requests (`Origin`); the protocol is stateless (no session id, GET returns 405) and the handshake sets `tools.listChanged` to `false` (no event stream, no notifications). **Loopback is not authentication:** while it is on, any local process can call the read tools (see [SECURITY.md](SECURITY.md)). Every list and call goes through the application's `IMcpToolProvider`, so the chat's access mode and confirmation cards stay in force (a write called from outside opens the confirmation card in the chat window). At most 16 connections are served at once (the rest get a best-effort 503 and the rejected sockets are capped and short-lived), tool calls run one at a time on background threads (never on the UI thread): the whole call is serialized, including a pending confirmation card, queued calls wait up to 5 seconds and then get JSON-RPC error `-32002` ("busy"), the wait is cancelled on a socket error (a client that half-closes its sending side still receives the response; a graceful close is noticed only when writing the response fails), and stopping the endpoint cancels a pending call and its confirmation card. The parser validates the framing before answering `Expect: 100-continue`, refuses requests with both `Transfer-Encoding: chunked` and `Content-Length`, with duplicate `Host`, `Transfer-Encoding` or `Origin` headers, with conflicting `Content-Length` values, or with invalid UTF-8 bodies, and a check in `TextHygieneTests` guards text files against control characters and U+FFFD. The setting is saved with the other settings (`ChatSettings.ExternalMcp`: `Enabled`, `Port`), takes effect immediately on `ChatHost.ApplySettings` and on the next host start, and a port that cannot be bound is reported as text without failing the settings save. The live endpoint and the last start error are exposed as `ChatHost.ExternalMcpEndpoint` and `ChatHost.ExternalMcpError`; the new `externalmcp` module (`ExternalMcpModule`) is part of `StandardModules()` and can be left out like the other modules. A host that must provide the endpoint before the chat window is opened only needs to create its `ChatHost` when the saved setting is enabled; the endpoint starts in `Build()` once the `ChatHost` is fully constructed (the constructor no longer starts it before it returns).

## [0.1.11] - 2026-12-15

### Fixed
- **The blinking dots stayed in the conversation forever** after an answer was interrupted because the settings changed (the notice “The answer was interrupted because the settings changed…” appeared, but the dots above it kept blinking and the chat looked as if the agent was still working). The chat forgot the dots element without taking it out of the conversation; now every place that ends or restarts the connection removes it, and a stale one can no longer survive a later update. A UI preview scenario (`settings-changed-while-busy`) changes the settings in the middle of an answer, twice, and fails the step if dots are left.

## [0.1.10] - 2026-12-15

### Added
- The confirmation card shows a **colour swatch** next to a colour that a tool is about to use. A colour written in a line of the card as `#RRGGBB` or `#AARRGGBB` (on its own, not inside a word or a link) gets a small rounded square in that colour in front of it; the text stays. A host or a module that draws in a colour (remarks and highlights on a document) writes the resolved value into the line, for example `color #FFFF00 (yellow)`, and the user sees the colour before approving, not just a name or a code. Nothing changes for lines without colours.

## [0.1.9] - 2026-12-14

### Fixed
- The model drop-down also works for **OpenCode**, **Goose** and your own ACP program. It was filled only for the programs of the catalog, so for these the list stayed empty without a word. The result of asking (or the reason the program cannot start, for example a missing Goose provider) is shown under the field, and a list that came back empty closes instead of hiding that line. Goose names the models of its provider without the provider, so its list offers `provider/model` (the provider is the typed prefix or `GOOSE_PROVIDER`) and a chosen entry works as it stands; the Goose list is not remembered between windows because it depends on the provider.

## [0.1.8] - 2026-12-14

### Fixed
- **Qwen Code and the other npm programs failed behind an antivirus or a company proxy** (“Connection error. (cause: SELF_SIGNED_CERT_IN_CHAIN …)”), although **Check the program** passed. Node.js ignores the Windows certificate store, where such a proxy installs its root; a replaced certificate hit only some connections, so the one-message check usually passed. The chat now starts the npm programs with `NODE_USE_SYSTEM_CA=1` (Node.js 22.19+, 24+; a value you set yourself is kept), **Check the program** opens six test connections with the program's Node.js to the hosts of the program's own service (Qwen Code: `api.qwen.ai`; the antivirus replaced those and left the npm registry alone, so a test of the registry said “all well”) and warns when some fail the certificate check, new `engines.json` field `hosts` names them for other programs, a certificate error gets advice (a newer Node.js or `NODE_EXTRA_CA_CERTS`), and one that comes as the text of the test answer is a failure, not “works”. See [Connecting models](docs/connections.md).
- With an external program chosen, the settings window opens on its **External engine** tab. Before, the model chip under the input field (and the engine chip) opened it with the built-in provider's page on screen and no tab marked.

### Changed
- The **Model** field of an external program is a drop-down list with a field for typing, not a bare text field. The list holds the models the program offered the last time it was asked (kept in `engine-models.json` in the data folder); opening an empty list asks the program once. Before, the models were shown only after **Check the program**, in a separate list below the field.

### Added
- `tools/KnowledgeLive`: a console harness that runs the behaviour tests of EzRag with the chat's own engine (built-in agent, extension client, `KnowledgeBaseSetup`, `ChatPrompts.System`) to check that a connected model acts on what the knowledge base says. See [testing](docs/testing.md).

## [0.1.7] - 2026-12-14

### Added
- **Knowledge base first.** A server marked as a knowledge base (set by **Add a knowledge base…**, a checkbox in the server form for other entries: `McpServerSetting.KnowledgeBase`) puts standing guidance into the system prompt: its documents are the primary source for any question and any action, they win over the model's own knowledge, and a request that a document forbids is answered by naming the rule, not by silent compliance or silent refusal. If the server has the tool `get_rules` (EzRag rule documents), the chat loads the rules once at connect and adds them to the prompt as binding; a failure is shown in the chat.

## [0.1.6] - 2026-12-13

### Added
- **Add a knowledge base…** (Settings → Extensions): the address and the access key of a server such as [EzRag](https://github.com/mahach666/EzRag) in one small window, with a **Check** button, instead of typing an address, a header and a confirmation mode by hand. Every MCP server also has a **Check the server** button. For hosts without a window: `KnowledgeBaseSetup` (`TryNormalizeAddress`, `Create`, `CheckAsync`).
- The `instructions` an MCP server sends in the handshake now reach the model, in the system prompt and marked as notes of that server (`IPromptNoteSource`, `McpExtensions.PromptNotes`). Until now they were read and dropped.

### Changed
- A picture in the answer of an MCP tool (content of type `image`) now goes to the model as an image (at most four per answer, each up to 8 MB); it used to be replaced by the text “binary content is not passed to the model”. This is what lets a knowledge base show the page or the drawing behind a search hit.

## [0.1.5] - 2026-12-13

### Added
- **Allow reading any folder on this computer** (Access → Files) and **Allow any host without asking** (Access → Network). Both ask for confirmation and name the risk. Reading anywhere never opens the chat's own settings and history; writing still needs a folder with the write right and a card for every change.
- The agent can **ask for a folder or a host** it needs: a card with **Allow for this chat**, **Always allow** and **Decline**. “Always allow” adds the folder (or host) to the saved settings without interrupting the answer. A declined card tells the model not to ask again.
- `FolderPolicy.AuthorizeAsync`, `FileAccessBroker`, `IFolderRequester`, `IAccessMemory`, `ConfirmationDecision.ApprovedAlways`, `ConfirmationRequest.ConfirmLabel` / `RememberLabel`, `ToolModuleContext.FileAccess` / `Access` for hosts that check file paths in their own tools.
- The system prompt says when files or the network are switched off, so the model tells the user where to turn them on instead of guessing.

### Changed
- `ChatHostServices.FilePolicy` returns `null` only when file access is off. With access on and an empty folder list it returns a policy that can ask; host tools should call `AuthorizeAsync` (the synchronous `Authorize` never asks).
- Saved settings and folders allowed on a card apply to the open chat at once; the file tools take a fresh policy on every call.

### Fixed
- **Sign in** for Qwen Code no longer ends with a request for an API key. Qwen Code offers only the key method over ACP and signs in through the browser on its own screen, so the button now opens the program in a console window (the confirmation says to choose the Qwen account sign-in in its menu, or type `/auth`, and finish it in the browser). New `engines.json` fields `loginInteractive` and `loginNote` give other programs the same.
- Qwen Code is started with `--approval-mode default`. Its own default is `auto` (its model approves the actions it judges safe), which skipped the chat's confirmation cards for file edits and commands.
- The error “computer file access is off” was also shown when access was **on** but the folder list was empty, and the access chip said the same. The messages now tell the truth (off, no folder allowed yet, outside the list, read only, service folder), name the path and the setting to change.
- Folder lines with the Russian flags `; запись` and `; чтение` (the form the Russian hint suggests) were read as part of the path (and the write flag was lost).

## [0.1.4] - 2026-12-13

### Fixed
- Answers show *italic* (`*text*`, `_text_`), `[text](address)` links and `>` quotes instead of raw markup. A link is shown as underlined text with its address in brackets and is not clickable (the chat does not open addresses on behalf of the model); a quote gets a bar on the left. Words with underscores (`snake_case`), a lone `*` and unfinished marks in a streaming answer stay plain text.

## [0.1.3] - 2026-12-13

### Added
- The **Install** button now covers every built-in program, not only the npm packages: OpenCode 2 and Goose are downloaded from the vendors' GitHub releases (a tested version, SHA-256 checked, unpacked into `<data folder>\engines\bin`), Cursor and Junie run the vendors' PowerShell installation command, Mistral Vibe is installed with `uv` (which is installed first when missing). The confirmation shows exactly what will run or be downloaded. Windows only.
- OpenCode and Goose show whether the program was found and have their own Install button on the **External engine** tab.
- `CliLive install` accepts `opencode` and `goose`.

### Fixed
- **New chat** after a long answer stayed scrolled to the bottom and hid the greeting; the window now scrolls to the top.

## [0.1.2] - 2026-12-13

### Added
- The **Install** button for command-line agents that are npm packages: shows the exact command, installs for the current user only into the chat's data folder and checks the program afterwards.
- `tools/CliLive`, a console harness for live checks of the agent catalog (list, probe, a full chat turn with a tool call through the bridge, MCP servers over stdio and HTTP), and the PowerShell and Node scripts in `tools/cli-live`.
- `engines.json` fields `loginArguments` (the program's own console sign-in) and `authMethods` (which ACP sign-in methods the chat may run).

### Changed
- **Check the program** and **Sign in** send a test message and report the answer. Programs that open a session without a sign-in (Claude adapter, Auggie) were reported as ready before.
- The sign-in picks the method that can actually work (a browser method that needs no key, then a console method, then the catalog's console command, then a key) instead of the first one the program lists. Codex lists its API-key method first.
- The reason a program keeps in the `data` of an error (“Internal error” plus the real cause) is shown.
- Models are also read from the session option with the category `model` (Claude adapter, Kilo, Codex), and chosen with `session/set_config_option`.
- Console sign-in works for `.cmd` programs (every npm CLI on Windows): the arguments must be plain, and the window stays open on an error.
- A program that opens a session and then stays silent (Kilo without a sign-in) is reported as possibly waiting for a sign-in, and keeps the sign-in methods it announced, so **Sign in** works; before it was a plain failure that lost them.
- Known start failures get a plain-language line after the program's own text: OpenCode 1 refusing the version 2 configuration, Goose without a provider (its `goose configure` settings are not read by the chat).
- OpenCode 2 is looked for under the name `opencode2` too.
- A program installed with the **Install** button is preferred to a copy installed elsewhere (it is searched before `PATH`).
- When OpenCode is missing, the message says that the chat prepares its configuration for OpenCode 2 and where to download it (the npm package `opencode-ai` is version 1).
- Claude adapter: only the Anthropic Console sign-in is offered; Kilo uses `kilo auth login`; Kimi needs Node.js 22; Qwen lists the OpenAI-compatible variables; Junie is found as `junie.bat`; the Cursor installer folder is searched.

### Fixed
- The desktop editions of Qwen Code and OpenCode were started instead of the command-line programs (found by the same file name, or typed into “Path to the program”) and opened a window instead of speaking ACP. The search now passes over Windows `.exe` files of the graphical subsystem, says when only a desktop application was found, and refuses such a path from the settings.
- MCP servers started through `npx` on Windows: `npx.cmd` is preferred to the script without an extension that cannot be started.

## [0.1.1] - 2026-12-12

### Added
- `NetIntelligentChat.Sources` carries the bridge for external engines (`nic-bridge.exe` and its files). A host that keeps the engines module gets it in `bridge\` next to its assembly; `<NicCopyBridge>false</NicCopyBridge>` switches the copy off. Before, the bridge was only a release asset.

### Changed
- The tests of the chat session against a real ACP process (the fake engine) live in this repository; the hosts no longer need the fake engine from the sources.

## [0.1.0] - 2026-12-12

First release.

### Added
- The chat window and the settings window (WPF, light and dark themes), the built-in agent for OpenAI-compatible providers, the chat history (DPAPI), the provider and model picker.
- The host API: `ChatProfile`, `ChatContext`, `IChatSurface`, `ToolSet`, `ChatHostBuilder`, modules (`files`, `web`, `mcp`, `content`, `datasets`, `toolsources`, `engines`).
- Access modes: Read only, Ask first and No confirmations; reasoning effort for the models that support it.
- Tools from other modules of the application (`IChatToolSource`) and MCP servers.
- Connecting models without an API key: sign-in with an OpenRouter account in the browser (the `accounts` module, part of `StandardModules()`) and a catalog of twelve command-line agents over ACP (Claude adapter, Codex, Gemini, Copilot, Qwen, Kimi, Cursor, Junie, Cline, Auggie, Kilo, Mistral Vibe) plus the user's own programs in `engines.json`. The programs do their own sign-in; every permission request becomes a confirmation card. See [Connecting models](docs/connections.md).
- Settings of every external engine are kept separately; the window can check a program, list its models and start its sign-in.
- Interface languages: English, Russian, Spanish, Portuguese, French, German, Italian, Chinese (Simplified), Japanese and Korean; instant language switch that keeps the conversation and the typed text. Hosts add their own translations with `Loc.Register`.
- NuGet packages `NetIntelligentChat.Core` (`netstandard2.0`), `NetIntelligentChat.Wpf` (`net48`, `net8.0-windows`) and `NetIntelligentChat.Sources` (the same code as sources for single-assembly hosts); the bridge for external engines as a release asset.
- Documentation site (docfx), contribution and security guidelines.

[Unreleased]: https://github.com/mahach666/NetIntelligentChat/compare/v0.5.0...HEAD
[0.5.0]: https://github.com/mahach666/NetIntelligentChat/compare/v0.4.2...v0.5.0
[0.4.2]: https://github.com/mahach666/NetIntelligentChat/compare/v0.4.1...v0.4.2
[0.4.1]: https://github.com/mahach666/NetIntelligentChat/compare/v0.4.0...v0.4.1
[0.4.0]: https://github.com/mahach666/NetIntelligentChat/compare/v0.3.1...v0.4.0
[0.3.1]: https://github.com/mahach666/NetIntelligentChat/compare/v0.3.0...v0.3.1
[0.3.0]: https://github.com/mahach666/NetIntelligentChat/compare/v0.2.0...v0.3.0
[0.2.0]: https://github.com/mahach666/NetIntelligentChat/compare/v0.1.20...v0.2.0
[0.1.20]: https://github.com/mahach666/NetIntelligentChat/compare/v0.1.19...v0.1.20
[0.1.19]: https://github.com/mahach666/NetIntelligentChat/compare/v0.1.18...v0.1.19
[0.1.18]: https://github.com/mahach666/NetIntelligentChat/compare/v0.1.17...v0.1.18
[0.1.17]: https://github.com/mahach666/NetIntelligentChat/compare/v0.1.16...v0.1.17
[0.1.16]: https://github.com/mahach666/NetIntelligentChat/compare/v0.1.15...v0.1.16
[0.1.15]: https://github.com/mahach666/NetIntelligentChat/compare/v0.1.14...v0.1.15
[0.1.11]: https://github.com/mahach666/NetIntelligentChat/compare/v0.1.10...v0.1.11
[0.1.10]: https://github.com/mahach666/NetIntelligentChat/compare/v0.1.9...v0.1.10
[0.1.9]: https://github.com/mahach666/NetIntelligentChat/compare/v0.1.8...v0.1.9
[0.1.8]: https://github.com/mahach666/NetIntelligentChat/compare/v0.1.7...v0.1.8
[0.1.7]: https://github.com/mahach666/NetIntelligentChat/compare/v0.1.6...v0.1.7
[0.1.6]: https://github.com/mahach666/NetIntelligentChat/compare/v0.1.5...v0.1.6
[0.1.5]: https://github.com/mahach666/NetIntelligentChat/compare/v0.1.4...v0.1.5
[0.1.4]: https://github.com/mahach666/NetIntelligentChat/compare/v0.1.3...v0.1.4
[0.1.3]: https://github.com/mahach666/NetIntelligentChat/compare/v0.1.2...v0.1.3
[0.1.2]: https://github.com/mahach666/NetIntelligentChat/compare/v0.1.1...v0.1.2
[0.1.1]: https://github.com/mahach666/NetIntelligentChat/compare/v0.1.0...v0.1.1
[0.1.0]: https://github.com/mahach666/NetIntelligentChat/releases/tag/v0.1.0
