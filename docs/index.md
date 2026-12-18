<p align="center"><img src="images/banner.png" alt="NetIntelligentChat" width="720"></p>

# NetIntelligentChat

A ready-made AI chat with an agent for desktop applications on .NET. The window, the agent, the providers and models, the history, files, the network and MCP extensions are shared; the tools, the texts and the name of your application you describe yourself.

## What it does

- A modern WPF window without XAML files: light and dark themes, a chat list, a model picker, formatted answers, confirmation cards for every write.
- A built-in agent inside your process, talking to any provider with an OpenAI-compatible API (OpenRouter, OpenCode, your own gateway, a local model).
- Your own tools: reads are always available, every write goes through a confirmation card, and the model cannot write in read-only mode.
- An opt-in External MCP endpoint for other agents: loopback HTTP only (off by default), with the same access mode and confirmation cards.
- Three access modes, reasoning effort, encrypted history.
- Ten interface languages: English, Russian, Spanish, Portuguese, French, German, Italian, Chinese (Simplified), Japanese and Korean.
- Modules the host switches on one by one: files, web, MCP extensions, the external MCP server, rules and commands, result sets, tools from other modules, external engines.

## Install

| Package | Use it when |
|---|---|
| `NetIntelligentChat.Wpf` (brings `NetIntelligentChat.Core`) | Your application can load extra assemblies. `net48` and `net8.0-windows` |
| `NetIntelligentChat.Sources` | Your plug-in must ship one assembly: the chat is compiled into your project |
| `NetIntelligentChat.Core` | The agent, providers and tools without any UI (`netstandard2.0`) |

```powershell
dotnet add package NetIntelligentChat.Wpf
```

## Where next

- [Getting started](getting-started.md): install the chat, describe your application, open the window.
- [Hosting guide](hosting.md): the profile, the tools, the modules, the first-run defaults.
- [Extensibility](extensibility.md): tools from other modules of your application, MCP servers.
- [Localization](localization.md): the interface languages and how to add one.
- [Architecture](architecture.md): the layers, the modules, the security model.
- [Development](development.md): build, tests, the layout of the repository.

## Links

- Source code: [github.com/mahach666/NetIntelligentChat](https://github.com/mahach666/NetIntelligentChat)
- Releases: [GitHub Releases](https://github.com/mahach666/NetIntelligentChat/releases)
- NuGet: [NetIntelligentChat.Wpf](https://www.nuget.org/packages/NetIntelligentChat.Wpf)
