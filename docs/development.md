# Development

## Requirements

- .NET SDK 8 or newer.
- Windows for the window code (`net48`, `net8.0-windows`) and the UI snapshots. The core (`netstandard2.0`) and its tests also build and run on Linux; so does the Wpf library for `net48`, with reference assemblies from NuGet.

## Build and test

```powershell
dotnet build NetIntelligentChat.sln -c Release -warnaserror
dotnet test tests/NetIntelligentChat.Core.Tests -c Release
```

Warnings are errors: the code builds with no warnings, and the XML documentation of the libraries is checked (`CS1570` and similar are errors; missing comments are not).

The window and its snapshots:

```powershell
dotnet run --project tests/NetIntelligentChat.UiPreview -c Release -- ui-preview
```

writes PNG files to `ui-preview/` (Windows only). See [testing](testing.md).

## Repository layout

| Path | What is there |
|---|---|
| `src/NetIntelligentChat.Core` | The core on `netstandard2.0`: the agent, providers, history, settings, MCP, modules, languages. Package `NetIntelligentChat.Core` |
| `src/NetIntelligentChat.Wpf` | The windows and the host builder. Package `NetIntelligentChat.Wpf` (`net48`, `net8.0-windows`) |
| `src/NetIntelligentChat.Sources` | Packs Core and Wpf as sources: package `NetIntelligentChat.Sources` |
| `src/NetIntelligentChat.Bridge` | `nic-bridge.exe`, stdio ↔ pipe, for external engines |
| `src/NetIntelligentChat.Demo` | The demo application; it compiles the chat from sources |
| `build/` | `NetIntelligentChat.props` (Core and Wpf as sources), `NetIntelligentChat.Core.props` (Core only) |
| `tests/NetIntelligentChat.Core.Tests` | Unit tests (`net8.0`) |
| `tests/NetIntelligentChat.FakeEngine` | A fake ACP engine for the session tests |
| `tests/NetIntelligentChat.UiPreview` | The UI snapshot bench (Windows) |
| `tests/PackageConsumer` | Two projects that use the packages like a stranger |
| `docs/` | This documentation (a docfx site) |

A project can reach a host in three ways (packages, the source package, a submodule: see [getting started](getting-started.md)). The Demo and the tests use the MSBuild files in `build/`, the same ones the source package ships, so the sources route is covered by every build.

## Conventions

- **English everywhere** in the repository: identifiers, comments, commit messages and the texts of the code. The only exceptions are the translation tables for other languages (`Core/Localization/Translations/`), the Russian sample dictionary of the demo and the tests that need non-English input.
- **User-visible text is a key.** Write it in English through `Loc.T/F/K`; never put a literal into a window. The guard tests fail when a language table lacks it. See [localization](localization.md).
- **The text the model sees stays English** (tool descriptions, results, the body of the system prompt).
- **Code-only WPF.** The windows are built in C#; only the styles are XAML, embedded and read at run time, so the Wpf sources build without the WPF markup compiler.
- **No blocking waits in tests** (`GetAwaiter().GetResult()` is an xUnit analyzer error).
- **A new setting** goes through `ChatSettings` with a default that keeps old settings files working.
- **Secrets** never go to a log or a file in clear text (`SecretRedactor`, `ISecretProtector`).

## Adding a module

Implement `IChatModule` and the roles you need (`IToolModule`, `ICommandModule`, `IEngineModule`) and give it a settings page keyed on `host.HasModule(id)`. See [architecture](architecture.md). A module's tools must respect the access modes: `ToolSet.Write` already does.

## Building this documentation

```powershell
dotnet tool restore
dotnet docfx docfx.json --warningsAsErrors
```

The site lands in `_site/`. The workflow `docs.yml` builds it on every change of `docs/` and, once the repository has a `main` branch, publishes it to GitHub Pages.
