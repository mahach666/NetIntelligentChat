# Connecting models: API keys, accounts and command-line agents

The chat can reach a model in three ways. They are independent; the user picks one in the settings window (the **Agent** list at the top, then the tabs below it).

| Way | Engine | What the user does | Who holds the credentials |
|---|---|---|---|
| **API key** | Built-in agent | Picks a provider template (or types an OpenAI-compatible address), pastes the key | The chat, encrypted with the host's secret protector (DPAPI in a Windows module) |
| **Account sign-in** | Built-in agent | Presses **Sign in with OpenRouter**, approves the access in the browser | The chat keeps the API key that OpenRouter creates for the user. It never sees the password |
| **Command-line agent** | External engine (ACP) | Installs a program such as `gemini` or `codex-acp`, picks it in the **Agent** list, presses **Sign in** if needed | The program itself. The chat never sees the sign-in, the token or the subscription |

The last way is how subscriptions are reached. The chat does not copy tokens out of any program and does not call a provider's private endpoints. It starts the provider's own program and talks to it over the [Agent Client Protocol](https://agentclientprotocol.com) (ACP, JSON-RPC on stdio). What the provider allows its own program to do with a subscription is therefore what the chat can do, and nothing more.

Both new ways are optional modules. `accounts` (sign-in with OpenRouter) is part of `StandardModules()`; the command-line agents belong to the external engines module, which a host adds with `.Module(new ExternalEnginesModule())` and which can be removed at compile time with `NicWithExternalEngines=false`.

## Which program for which service

The catalog is `CliCatalog.BuiltIn`. Every entry can be replaced or extended by the user (see [engines.json](#your-own-programs-enginesjson)).

| Entry | Program the chat starts | How the user signs in | Terms to keep in mind |
|---|---|---|---|
| Claude | `claude-agent-acp` (npm `@agentclientprotocol/claude-agent-acp`, Node.js 22+) | API key (`ANTHROPIC_API_KEY`) or Amazon Bedrock / Google Vertex credentials, as environment variables | Anthropic does not allow other applications to offer a Claude.ai login or to route requests through a subscription. Use an API key or a cloud credential here; use the subscription only inside Claude Code itself |
| Codex (OpenAI) | `codex-acp` (npm `@agentclientprotocol/codex-acp`) | **Sign in** opens the Codex program's own ChatGPT login in the browser, or `OPENAI_API_KEY` | The sign-in belongs to the Codex program on this computer |
| Gemini | `gemini --acp` | Run `gemini` once in a terminal (Google account or API key), or `GEMINI_API_KEY` | The unmodified Gemini CLI does the sign-in |
| GitHub Copilot | `copilot --acp` | Run `copilot` once and `/login`; a Copilot subscription is required | The chat never handles a Copilot token; it starts GitHub's official CLI |
| Qwen Code | `qwen --acp` | Run `qwen` once, or the provider's API key | |
| Kimi | `kimi acp` | Run `kimi` once and sign in | |
| Cursor | `cursor-agent acp` | `cursor-agent login` once | |
| Junie (JetBrains) | `junie --acp=true` | JetBrains account in the Junie CLI, or `JUNIE_API_KEY` | |
| Cline | `cline --acp` | `cline auth` once | |
| Auggie (Augment) | `auggie --acp` | `auggie login` once | Auto-update is switched off for the child process |
| Kilo | `kilo acp` | `kilo` once, or a provider key | |
| Mistral Vibe | `vibe-acp` | `MISTRAL_API_KEY`, or the `vibe` command once | |
| OpenCode, Goose, another ACP engine | as configured | as configured | These three are *isolated* by the chat (see below); the catalog programs are not |

The launch lines follow the ACP registry. If a program changes its flag, correct it with **Extra arguments** in the settings, or replace the entry in `engines.json`.

## Sign in with OpenRouter

On the **Model** tab, when the provider's address is OpenRouter's, a **Sign in with OpenRouter** button appears under the key field.

1. The chat starts a one-shot listener on `127.0.0.1` (and `::1`) on a free port and opens OpenRouter's authorization page in the browser with a PKCE challenge (S256) and a random `state`.
2. The user signs in to OpenRouter in the browser and approves the access.
3. The browser comes back to `http://localhost:<port>/callback?code=…`. Only a `GET` of that exact path is accepted; anything else gets 404 or 405. The result page carries a strict Content-Security-Policy and does not echo the query.
4. The chat exchanges the code and the PKCE verifier at `https://openrouter.ai/api/v1/auth/keys` and puts the returned key into the key field. The user presses **Save**; from there it is stored like any pasted key.

If the browser cannot be opened, the authorization link is shown in a read-only box to copy. The same button cancels a sign-in that is waiting. A `state` that does not match is ignored; error texts never include response bodies.

## Command-line agents

### One-time setup

1. Install the program (the settings page shows the install line for the chosen entry).
2. Choose it in the **Agent** list. A new **External engine** tab appears.
3. The page shows whether the program was found (`PATH` and the usual install folders such as the npm, Cargo, Volta, WinGet and pnpm folders), how to sign in and the provider's terms.
4. Press **Check the program**. The chat starts it, performs the ACP handshake and opens a test session without any tools. It reports one of: ready (with the number of models it offers), needs sign-in, failed (with the program's last stderr lines). The models it offers are listed in a drop-down that fills the **Model** field.
5. If it needs a sign-in, press **Sign in** (below).

Path, extra arguments, model and environment variables are remembered **per engine**: switching between Gemini and Codex in the list does not mix them up. Secret-looking variables (names with KEY, TOKEN, SECRET, PASSWORD) are encrypted like any other key.

### Sign in

The program tells the chat how it can be signed in (`authMethods` in the ACP `initialize` answer):

- **`agent` method.** The chat sends `authenticate`; the program opens its own browser page or window. The chat waits (up to 5 minutes) and checks that a session can then be opened.
- **`terminal` method.** The program needs an interactive console. The chat first shows the exact command (file name and arguments) and the environment variables it will **not** apply, and starts the console only after the user confirms. It is never offered for `.cmd`/`.bat` shims, for more than 20 arguments or arguments over 200 characters, and variables that change program lookup, loading, proxy or TLS (`PATH`, `NODE_OPTIONS`, `*_PROXY`, `SSL_CERT_*`, `LD_*`, …) are skipped.
- **No method.** The chat shows the entry's sign-in instruction.

When a chat conversation starts and the program answers `auth_required`, an `agent` method runs automatically (with a notice in the chat). A `terminal`-only program gets a message that points to the settings page instead of opening a console by itself.

### Not installed: running through npx

For entries that have an npm package, **If the program is not installed, run it through npx** starts `npx -y <package>` instead. It is **off by default**: it downloads and runs code from the npm registry on first use, which many companies do not allow. An explicit path in the settings is never silently replaced by npx.

### What the chat does and does not restrict

OpenCode and Goose are configured by the chat to be isolated (own configuration and data folder, no shell, no files). The catalog programs run with the user's own profile, because their sign-in and configuration live there. So:

- every permission request of the program (files, commands, network) is shown to the user as a confirmation card in the chat window; nothing is allowed automatically;
- the application's tools reach the program over MCP through `nic-bridge`, as for the other engines, and the chat's instructions are added to the first request;
- environment variables of the host application whose names start with one of `ChatProfile.SecretEnvironmentPrefixes` are removed from the program's environment;
- the files, network and MCP extensions of the chat itself belong to the built-in agent, not to these programs.

### Your own programs: `engines.json`

Any ACP-speaking command-line agent can be added without code. In the settings, press **Add your own program…**: the chat creates `engines.json` in its data folder (with an `example` entry that is ignored) and shows it in Explorer. Edit it and reopen the settings.

```json
{
  "engines": [
    {
      "id": "my-agent",
      "name": "My agent",
      "executables": ["my-agent.cmd", "my-agent.exe"],
      "arguments": ["acp"],
      "npx": "my-agent-package",
      "env": { "MY_AGENT_NO_UPDATE": "1" },
      "installHint": "How to install it.",
      "signInHint": "How to sign in.",
      "terms": "Anything from the provider's terms the user should know.",
      "apiKeyVariables": ["MY_AGENT_API_KEY"],
      "homePage": "https://example.com/my-agent"
    }
  ]
}
```

| Field | Rule |
|---|---|
| `id` | Required. Lower-case letters, digits, `-` and `_`, up to 32 characters. `builtin`, `opencode`, `goose` and `custom` are reserved. An id of a catalog entry replaces that entry |
| `executables` | File names only (no folders, no `\ / : * ? " < > |`). Give `executables`, `npx` or both |
| `arguments` | Passed after the program name; the flag that switches it into ACP mode |
| `npx` | An npm package name, optionally with `@version`. Used only when the user allows npx |
| `env` | Variables the program always gets. Values the user types in the settings win |
| `installHint`, `signInHint`, `terms`, `apiKeyVariables`, `homePage` | Shown on the settings page |

An entry with a problem is skipped and the reason is shown on the settings page; the other entries still load.

## For hosts

- `ChatHostBuilder.StandardModules()` includes the `accounts` module. If sign-in in a browser is not allowed in your product, register the modules you want one by one with `.Module(...)` instead of calling `StandardModules()`; without `accounts` the button does not appear and nothing listens on a local port.
- Compile out the command-line agents entirely with `NicWithExternalEngines=false`; the settings window then shows only the built-in agent and no engine code is in the assembly.
- All texts are English keys translated through `Loc`; the catalog hints are translated at display time. Entries from `engines.json` are shown as written.
- Tests that cover this: `tests/NetIntelligentChat.Core.Tests/ConnectionsTests.cs` (catalog, launcher, profile, per-engine settings, ACP sign-in against the fake engine in `tests/NetIntelligentChat.FakeEngine`, the OpenRouter flow against a real loopback receiver).
