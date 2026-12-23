<p align="center"><img src="docs/images/banner.png" alt="NetIntelligentChat" width="720"></p>

# NetIntelligentChat

[![CI](https://github.com/mahach666/NetIntelligentChat/actions/workflows/ci.yml/badge.svg)](https://github.com/mahach666/NetIntelligentChat/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/mahach666/NetIntelligentChat)](https://github.com/mahach666/NetIntelligentChat/releases/latest)
[![NuGet](https://img.shields.io/nuget/v/NetIntelligentChat.Wpf)](https://www.nuget.org/packages/NetIntelligentChat.Wpf)
[![Docs](https://github.com/mahach666/NetIntelligentChat/actions/workflows/docs.yml/badge.svg)](https://mahach666.github.io/NetIntelligentChat/)
[![License](https://img.shields.io/badge/license-Apache--2.0-blue)](LICENSE)

A ready-made AI chat with an agent for desktop applications on .NET: Pilot, Revit and others. The window, the agent, the providers and models, the history, files, the network and MCP extensions are shared. Everything that belongs to your application (the tools, the texts, the name) you describe yourself, and the chat does the rest.

[**Documentation site**](https://mahach666.github.io/NetIntelligentChat/) · [Getting started](docs/getting-started.md) · [Hosting guide](docs/hosting.md) · [Languages](docs/localization.md) · [Changelog](CHANGELOG.md)

## What it does

- **A modern WPF window without XAML files.** Light and dark themes, a chat list, one window under the input box for the provider or agent program, the model and the effort, formatted answers with tables and code, confirmation cards for every write.
- **A built-in agent inside your process.** It talks to any provider with an OpenAI-compatible API (OpenRouter, OpenCode Go and Zen, your own gateway, a local model; the settings have ready templates), streams the answer and runs chains of tool calls. No external program is started unless you add the optional engines module.
- **Your tools.** You describe the tools of your application once (`ToolSet`, or your own `IMcpToolProvider`). Reads are always available, every write goes through a confirmation card, and a model can never write when the user chose read-only mode.
- **Three access modes**, a list under the input box (Shift+Tab cycles): **Read only** (default), **Ask first** (every change is confirmed with a card) and **No confirmations** (no cards). The last one is off until the host offers it and the user allows it in the settings, and it is never remembered between sessions.
- **Tools for external MCP agents (External MCP).** An opt-in switch in **Settings → Extensions** exposes the application's tools to other MCP clients over a loopback-only HTTP endpoint (`http://127.0.0.1:37500/mcp` by default); it is off by default, and the chat's access mode and confirmation cards stay in force for every external call.
- **Reasoning effort** (Auto, Low, Medium, High, Max) for the models that support it.
- External engines: their models, efforts and account limits under the input box, and updates of their programs.
- **Ten interface languages**: English, Russian, Spanish, Portuguese, French, German, Italian, Chinese (Simplified), Japanese and Korean. The language follows the host application, then Windows, and the user can change it in the settings; the switch is instant and keeps the conversation and the typed text. See [docs/localization.md](docs/localization.md) for how to add one.
- **Chat history**, encrypted with the Windows data protection API (DPAPI), as are the secrets in the settings.
- **Modules** that the host switches on one by one: files, web, MCP extensions, the external MCP server, rules and commands, result sets, tools from other modules of the application, and external engines (OpenCode, Goose and twelve command-line agents over ACP).
- **Three ways to connect a model**: an API key, a sign-in in the browser (OpenRouter) and the user's own command-line agent that does its own sign-in. See [docs/connections.md](docs/connections.md).
- **Code Mode for large tool catalogs.** Call `ChatHostBuilder.UseCodeMode()` to expose all enabled built-in agent tools through `search` and `execute`. With a standalone `IMcpToolProvider`, call `provider.UseCodeMode()`. In both cases, the model discovers tools through code and runs a JavaScript async arrow function in a local Jint sandbox against the same tools, with the same access mode, confirmation cards, file policy, result sets and logging, returning only compact JSON ([docs/code-mode.md](docs/code-mode.md)).

## Host updates

A docked chat in a native application can use `ChatHostBuilder.SettingsOwner(hwnd)` to keep the settings dialog above its host window. Pass the main window handle on the UI thread. WPF applications can rely on the default owner.

Register `ChatHostBuilder.Updates` to add **Settings → Updates**. Without a callback the tab is hidden. Automatic checks when the chat opens are off by default. A manual check passes `true` to the callback. A host can use its own catalog, internal service or file share.

For example, given an application-specific `catalog` and `installer`, the host can supply a check like this.

```csharp
builder.Updates(async (manual, token) =>
{
    var package = await catalog.FindNewerAsync(manual, token);
    if (package == null) return new ChatUpdate("Up to date.");
    return new ChatUpdate($"Available version {package.Version}",
        $"Install {package.Version} for this user?",
        ct => installer.VerifyAndApplyAsync(package, ct));
});
```

`ChatUpdate` is in `NetIntelligentChat.Core.Host`. Return a message alone for status or an unavailable installer. WPF asks for confirmation before invoking the install callback, which returns a status string. A new check or installation invalidates the previous offer. The host owns version selection, network policy, permissions and restart handling. Bind the offer to the exact target and package, then revalidate the destination and verify the bytes before applying. Keep changes to the installation inside the install callback.

## Files, goals and desktop control

The built-in agent supports attachments, goals and MCP extensions with your configured model API. OpenCode and other ACP agents are optional. Image understanding depends on the model and its API endpoint.

Use the paperclip, drop files onto the chat or copy files in Explorer and paste them with Ctrl+V. Screenshots can also be pasted. For long lists use Paperclip → Paste file paths… and enter full paths one per line or enclosed in double quotes. Windows can truncate a list typed into its Browse dialog at 259 characters. Review the list and remove unwanted items before sending. Sending shares selected content with the configured agent and potentially its model provider. It grants no folder access. The local transcript records filenames. Answers and tool outputs can quote file contents.

Each message can include up to six files or PDF pages, 60,000 extracted characters and 24 MiB of encoded images. Each input file must also fit in 24 MiB. Use UTF-8 or BOM-marked text, CSV, JSON, code, PNG, JPEG or BMP. For a multipage PDF select a page or a range such as `2-4`. Windows renders the selected pages. PdfPig extracts the text layer and Windows OCR tries to read scans and screenshots. OCR depends on installed languages. Check dimensions against the original. A text-only model cannot inspect linework. If a file is marked image only, choose an image-capable provider and agent. Reattach files after reopening a chat.

When file tools are enabled, the agent can also use `fs_read` for images and, in hosts with Windows PDF support, one PDF page at a time. Use `offset` as the page number starting at 1. Folder permissions and the configured file size limit still apply. Attach selected pages directly for larger documents.

Start with the flag or `/goal Check the door schedule`. Use `/goal status`, `/goal pause`, `/goal resume` or `/goal clear`. A run allows up to five agent turns, continuing only on an explicit continuation signal from the agent. Esc pauses the run. An error, a declined request or missing continuation stops automatic progress. Opening history never restarts a task. Completion is reported by the model. During a goal, the chat removes a final standalone `[GOAL_CONTINUE]` or `[GOAL_DONE]` line from the displayed, copied and saved reply. Ordinary messages keep these lines.

For optional desktop control install [DeskDive](https://github.com/lymvista/DeskDive) separately. In Settings → Extensions select DeskDive and locate `deskdive.exe`. Enable the preset and allow local MCP programs only if intended. It runs `deskdive mcp` over stdio. Every call requires confirmation, including observations. Screenshots may expose other windows to the model.

PDF and OCR in this section require the source host option `NIC_WINDOWS_DOCUMENTS` used by the demo, Revit and Pilot. Add PdfPig 0.1.16 and Windows API references (Microsoft.Windows.SDK.Contracts 10.0.19041.1 on net48, or a Windows 10.0.19041.0 target on modern .NET). The standard Wpf binary supports text and image attachments without these dependencies. Agents implementing `IAttachmentAgent` receive `ChatPrompt` including images. Legacy connections receive text only.

## Install

Pick one of three ways.

| Package | Use it when |
|---|---|
| [`NetIntelligentChat.Wpf`](https://www.nuget.org/packages/NetIntelligentChat.Wpf) (brings `NetIntelligentChat.Core`) | Your application can load extra assemblies. `net48` and `net8.0-windows`. |
| [`NetIntelligentChat.Sources`](https://www.nuget.org/packages/NetIntelligentChat.Sources) | Your plug-in must ship **one** assembly, for example a module loaded into Pilot or Revit next to other modules with their own Newtonsoft.Json. The chat is compiled into your project. |
| [`NetIntelligentChat.Core`](https://www.nuget.org/packages/NetIntelligentChat.Core) | You want the agent, the providers and the tools without any UI (`netstandard2.0`). |

A plug-in that only wants to **give its tools** to a chat that already runs in the same application needs none of these: it takes [`NetIntelligentChat.Contracts`](https://www.nuget.org/packages/NetIntelligentChat.Contracts), a few source files ([Extensibility](docs/extensibility.md)).

```powershell
dotnet add package NetIntelligentChat.Wpf
```

or, for a single assembly:

```powershell
dotnet add package NetIntelligentChat.Sources
dotnet add package Newtonsoft.Json
```

The same packages are attached to every [GitHub release](https://github.com/mahach666/NetIntelligentChat/releases/latest) together with `nic-bridge-<version>.zip` (the bridge that external engines need; the Sources package already carries it) and `SHA256SUMS.txt`. A git submodule plus `build/NetIntelligentChat.props` also works; [Getting started](docs/getting-started.md) shows all three.

## Quick start

```csharp
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Tools;
using NetIntelligentChat.Wpf.Hosting;

var host = new ChatHostBuilder(new ChatProfile
    {
        ProductId = "RevitIntelligentChat",          // the data folder in %LocalAppData%
        AppName = "Revit",
        ToolServerName = "revit",
        SystemPrompt = "You are an assistant inside Revit. Get model data with the tools.",
        Branding = new ChatBranding { WelcomeTitle = "How can I help in Revit?" /* … */ },
    }, dispatcher)
    .Context(new ChatContext("Project.rvt", "local"))
    .Surface(new MySurface())                        // where to show the chat: a tab, a window, a pane
    .Tools(services => new ToolSet(services.Mode, services.Confirmations, services.Log)
        .Read("get_selection", "The selected elements", schema, (args, ct) => …)
        .Write("set_parameter", "Changes a parameter", schema, args => new ConfirmationRequest { … }, (args, ct) => …))
    .StandardModules()                               // files, web, MCP extensions, the external MCP server, rules and commands, result sets, module tools, sign-in with an account
    .Build();
host.OpenChat();
```

The [hosting guide](docs/hosting.md) explains every part. A working sample with three teaching tools and a plain window is in [`src/NetIntelligentChat.Demo`](src/NetIntelligentChat.Demo).

## Modules

| Module | What it gives | How to leave it out |
|---|---|---|
| `files` | The `fs_*` tools inside the folders the user allowed (or any folder for reading, or a folder the agent asks for on a card); writes go through a card | Do not call `Module(new FilesModule())`: no settings page, no tools |
| `web` | The `web_fetch` tool; the user approves every new host | The same |
| `mcp` | Extensions: MCP servers over HTTP and, if allowed, local ones | The same |
| `externalmcp` | The chat's own MCP server for external agents: an opt-in loopback HTTP endpoint (`http://127.0.0.1:37500/mcp` by default) that exposes the application's tools with the same access mode and confirmation cards; off until the user turns it on in **Settings → Extensions** | The same: without the module the section is not in the settings and no endpoint is created |
| `content` | Rules and commands (`/name`) from the user's folders | The same |
| `datasets` | Result sets (tables s1, s2, …) with `set_view`, `set_transform`, `set_drop`; with the folders from `files` also `set_load` and `set_export` (CSV, XLSX, JSON) | The same |
| `toolsources` | Tools that other modules of the application hand to the chat through `IChatToolSource` and `ChatToolSources.Register(...)`; the built-in agent and the external engines get them; off until the user turns them on ([docs/extensibility.md](docs/extensibility.md)) | The same |
| `accounts` | The **Sign in with OpenRouter** button next to the key field: OAuth in the browser, the chat never sees a password ([docs/connections.md](docs/connections.md)) | Register modules one by one instead of `StandardModules()`: no button, nothing listens on a local port |
| `engines` | External engines (OpenCode, Goose and the catalog of command-line agents over ACP) and the bridge `nic-bridge.exe` | Do not add it; to drop the code from the build entirely set `<NicWithExternalEngines>false</NicWithExternalEngines>` |

`StandardModules()` adds `files`, `web`, `mcp`, `externalmcp`, `content`, `datasets`, `toolsources` and `accounts`. External engines are added separately: `.Module(new ExternalEnginesModule())`. You write your own module with `IToolModule`, `ICommandModule` or `IEngineModule` ([docs/architecture.md](docs/architecture.md)).

## Documentation

The same pages are published as a searchable site: <https://mahach666.github.io/NetIntelligentChat/>.

| | |
|---|---|
| [Getting started](docs/getting-started.md) | Install, connect, first run |
| [Hosting guide](docs/hosting.md) | The profile, tools, modules, first-run defaults, files for host tools |
| [Extensibility](docs/extensibility.md) | Tools from other modules (`IChatToolSource`) and MCP servers |
| [Connecting models](docs/connections.md) | API keys, sign-in with an account, command-line agents, provider terms, `engines.json` |
| [Localization](docs/localization.md) | Languages, host texts, how to add a language |
| [Architecture](docs/architecture.md) | Layers, modules, security |
| [Window design](docs/design.md) | Principles of the interface and how it is checked |
| [Testing](docs/testing.md) | Unit tests, UI snapshots, UI automation ids |
| [Development](docs/development.md) | Build, tests, repository layout, conventions |
| [Releasing](docs/releasing.md) | Versioning, GitHub release, publishing to nuget.org |

## Requirements

- .NET Framework 4.8 or .NET 8 (Windows) for the window; the core runs on `netstandard2.0`.
- To build: .NET SDK 8 or newer. The core and its tests also build and run on Linux; the window and its snapshots need Windows.

## Build and test

```powershell
dotnet build NetIntelligentChat.sln -c Release -warnaserror
dotnet test tests/NetIntelligentChat.Core.Tests -c Release
```

The windows are checked on Windows by the CI step "UI snapshots" (see [docs/testing.md](docs/testing.md)).

## Repository layout

- `src/NetIntelligentChat.Core`: the core on `netstandard2.0` (agent, providers, history, settings, MCP, modules, languages).
- `src/NetIntelligentChat.Wpf`: the windows and the host builder (WPF, no XAML compiler).
- `src/NetIntelligentChat.Sources`: the package that ships Core and Wpf as sources.
- `src/NetIntelligentChat.Contracts`: the package for modules that give their tools to the chat, five source files of Core.
- `src/NetIntelligentChat.Bridge`: the stdio ↔ pipe bridge for external engines.
- `src/NetIntelligentChat.Demo`: the demo application.
- `tests/`: the core tests, a fake engine, a stub module, the UI snapshot bench and the package consumers.
- `build/`: MSBuild files for hosts that compile the chat as sources.

## Contributing and security

See [CONTRIBUTING.md](CONTRIBUTING.md). Report vulnerabilities as described in [SECURITY.md](SECURITY.md), not in public issues. Licensed under the [Apache License 2.0](LICENSE).
