# Changelog

All notable changes are listed here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), the versions follow [Semantic Versioning](https://semver.org/).

## [Unreleased]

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

[Unreleased]: https://github.com/mahach666/NetIntelligentChat/compare/v0.1.1...HEAD
[0.1.1]: https://github.com/mahach666/NetIntelligentChat/compare/v0.1.0...v0.1.1
[0.1.0]: https://github.com/mahach666/NetIntelligentChat/releases/tag/v0.1.0
