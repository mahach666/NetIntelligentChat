# Connecting models: API keys, accounts and command-line agents

The chat can reach a model in three ways. They are independent; the user picks one in the settings window (the **Agent** list at the top, then the tabs below it).

| Way | Engine | What the user does | Who holds the credentials |
|---|---|---|---|
| **API key** | Built-in agent | Picks a provider template (or types an OpenAI-compatible address), pastes the key | The chat, encrypted with the host's secret protector (DPAPI in a Windows module) |
| **Account sign-in** | Built-in agent | Presses **Sign in with OpenRouter**, approves the access in the browser | The chat keeps the API key that OpenRouter creates for the user. It never sees the password |
| **Command-line agent** | External engine (ACP) | Installs a program such as `gemini` or `codex-acp`, picks it in the **Agent** list, presses **Sign in** if needed | The program itself. The chat never sees the sign-in, the token or the subscription |

The last way is how subscriptions are reached. The chat does not copy tokens out of any program and does not call a provider's private endpoints. It starts the provider's own program and talks to it over the [Agent Client Protocol](https://agentclientprotocol.com) (ACP, JSON-RPC on stdio); the `claude` program has no ACP mode, so the chat uses its own message stream instead. What the provider allows its own program to do with a subscription is therefore what the chat can do, and nothing more.

Both new ways are optional modules. `accounts` (sign-in with OpenRouter) is part of `StandardModules()`; the command-line agents belong to the external engines module, which a host adds with `.Module(new ExternalEnginesModule())` and which can be removed at compile time with `NicWithExternalEngines=false`.

## Which program for which service

The catalog is `CliCatalog.BuiltIn`. Every entry can be replaced or extended by the user (see [engines.json](#your-own-programs-enginesjson)).

| Entry | Program the chat starts | How the user signs in | Terms to keep in mind |
|---|---|---|---|
| Claude | `claude` (the program itself; npm `@anthropic-ai/claude-code` or the installer from claude.com/claude-code) | **Sign in** runs `claude auth login`: the program opens its own login page. If you already use `claude` in a terminal, you are signed in. Or `ANTHROPIC_API_KEY` | It answers with your own account and counts against its limits; Anthropic's terms apply. They do not say directly whether another application may start the program with a subscription; if that matters to you, use an API key. See [below](#programs-that-need-a-note) |
| Claude (Agent SDK adapter) | `claude-agent-acp` (npm `@agentclientprotocol/claude-agent-acp`, Node.js 22+) | API key (`ANTHROPIC_API_KEY`) or Amazon Bedrock / Google Vertex credentials, as environment variables | Anthropic does not allow products built on its Agent SDK to offer a Claude.ai login or to route requests through a subscription. Use an API key or a cloud credential here |
| Codex (OpenAI) | `codex-acp` (npm `@agentclientprotocol/codex-acp`) | **Sign in** opens the Codex program's own ChatGPT login in the browser, or `OPENAI_API_KEY` | The sign-in belongs to the Codex program on this computer |
| Gemini | `gemini --acp` | Run `gemini` once in a terminal (Google account or API key), or `GEMINI_API_KEY` | The unmodified Gemini CLI does the sign-in |
| GitHub Copilot | `copilot --acp` | Run `copilot` once and `/login`; a Copilot subscription is required | The chat never handles a Copilot token; it starts GitHub's official CLI |
| Qwen Code | `qwen --acp --approval-mode default` | Run `qwen` once, or the provider's API key | The mode keeps its own approval of actions off, so every file edit and command comes to the chat as a confirmation card (Qwen Code itself defaults to `auto`, where its model approves what it judges safe) |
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

### Programs that are already installed

The chat looks for the programs of the catalog by itself: in the `PATH` (also the folders added to it after the application started) and in the usual install folders. It looks at files only; no program is started, and no configuration or sign-in of a program is read.

- In the **Agent** list the programs of this computer come first and are marked “(installed)”. “(installed, needs an adapter)” means that the program is there but the chat needs a small adapter to talk to it (Codex): **Install** adds it.
- While no model is set up, the first screen of the chat offers the installed programs as buttons. One click selects the program; nothing else has to be set up if you are signed in to it. OpenCode and Goose are not offered there: the chat gives them a configuration of its own, which needs a provider and a key first.

### One-time setup

1. Install the program. The **Install** button does it for every built-in entry, for the current user only, with no administrator rights. It first shows what will happen and asks to continue:
   - npm packages (Claude, its adapter, Codex, Gemini, Copilot, Qwen, Kimi, Cline, Auggie, Kilo): the exact `npm install -g --prefix …` command, into `<data folder>\engines\npm`. It needs Node.js (npm); the button says so when it is missing. The program is checked afterwards.
   - OpenCode 2 and Goose (their own panel on the **External engine** tab): the vendor's Windows release archive from GitHub, a fixed tested version (OpenCode 2.5.1, Goose 1.63.0). The chat compares the SHA-256 of the download with the value built into it and unpacks the one program file into `<data folder>\engines\bin`; a file that does not match is deleted and nothing is installed. Installing again replaces the program (close it first).
   - Cursor and Junie: the vendors' own PowerShell installation command (`irm '<their script>' | iex`), run with `-NoProfile -ExecutionPolicy Bypass`; the script puts the program into the user's profile (Cursor: `%LOCALAPPDATA%\cursor-agent`; Junie: `~\.local\bin`).
   - Mistral Vibe: `uv tool install --python 3.14 mistral-vibe`; when `uv` is missing, its installer (`irm 'https://astral.sh/uv/install.ps1' | iex`) runs first and the dialog lists both commands.
   Entries replaced or added in `engines.json` get the button only when they name an npm package. The Windows installers are used on Windows only. A newer build of a downloaded program is installed by the program itself or by a newer chat (the versions are pinned together with their checksums).
2. Choose it in the **Agent** list. A new **External engine** tab appears.
3. The page shows whether the program was found (`PATH` and the usual install folders such as the npm, Cargo, Volta, WinGet and pnpm folders), how to sign in and the provider's terms.
4. Press **Check the program**. The chat starts it, performs the ACP handshake, opens a test session without any tools and sends it one short message (“Reply with the single word OK.”). Opening a session is not enough: several programs (Claude adapter, Auggie) open one without a sign-in and only fail on the first message. It reports one of: ready (it answered, with the time it took and the number of models it offers), needs sign-in, failed (with the reason the program put into the error, or its last stderr lines). The **Model** field is a drop-down list with a field for typing: the list holds the models the program offered the last time it was asked (the chat remembers them in `engine-models.json` in its data folder, so the list is full when the window opens again), and opening an empty list asks the program for them once (the same for OpenCode, Goose and your own ACP program; they have no check panel, so a line under the field says what came back or what stops the program from starting, for example that Goose still needs its provider). Goose lists its models without the provider, so the chat offers them as `provider/model`, with the provider typed before the first `/` or taken from `GOOSE_PROVIDER`. Any identifier can still be typed by hand.
5. If it needs a sign-in, press **Sign in** (below).

A program must be the command-line one: the desktop editions of Qwen Code and OpenCode install an `.exe` with the same name and open a window instead of speaking ACP. The search passes over Windows `.exe` files of the graphical subsystem (and says that only a desktop application was found), and a path in the settings that points to one is refused with an explanation.

Path, extra arguments, model, effort and environment variables are remembered **per engine**: switching between Gemini and Codex in the list does not mix them up. Secret-looking variables (names with KEY, TOKEN, SECRET, PASSWORD) are encrypted like any other key.

### Sign in

The program tells the chat how it can be signed in (`authMethods` in the ACP `initialize` answer):

Programs list several methods and the first one is not always the usable one (Codex lists its API-key method first; Kilo's ACP login does nothing). The chat chooses in this order:

1. **An `agent` method that needs no key.** The chat sends `authenticate`; the program opens its own browser page or window. The chat waits (up to 5 minutes), checks that a session can then be opened and that the program answers a test message. A method that asks for a key (`_meta.api-key`, or an `…_API_KEY` variable in its description) is not run: the chat tells which variables to add to the engine's environment instead.
2. **A `terminal` method.** The program needs an interactive console. The chat first shows the exact command and the environment variables it will **not** apply, and starts the console only after the user confirms. The program may name its own command (`_meta.terminal-auth`); it must be a file that exists on this computer. A `.cmd`/`.bat` shim (all npm programs on Windows) is started through the command processor only when every argument is plain (letters, digits and `_ . : = / \ @ + , -`); the console stays open at the end (`pause`) so an error can be read. More than 20 arguments or arguments over 200 characters are refused, and variables that change program lookup, loading, proxy or TLS (`PATH`, `NODE_OPTIONS`, `*_PROXY`, `SSL_CERT_*`, `LD_*`, …) are skipped.
3. **The catalog's console command** (`loginArguments`, for example `kimi login`, `auggie login`, `cline auth`, `kilo auth login`), when the program has no usable method. For a program that has no login command and signs the user in on its own screen (`loginInteractive`, Qwen Code) the chat starts the program without arguments in the console window, after the confirmation has told the user what to do there (`loginNote`).
4. **A key.** The chat shows the variables to add to the engine's environment and the entry's sign-in instruction.

An entry can restrict the methods the chat may run with `authMethods` (an empty list: none). The Claude adapter offers a login with a claude.ai subscription and one with an Anthropic Console account; only the Console one (`console-login`) is allowed, because Anthropic does not allow products built on its Agent SDK to sign in with a subscription.

When a chat conversation starts and the program answers `auth_required`, a key-less `agent` method runs automatically (with a notice in the chat). A program that needs a console or a key gets a message that points to the settings page instead of opening a console by itself.

### Programs that need a note

- **OpenCode**: the chat writes the configuration of OpenCode **2**. The npm package `opencode-ai` is version 1 and refuses it (“V2 permissions are not supported by OpenCode V1”); download version 2 for Windows from [opencode.ai/v2/docs](https://opencode.ai/v2/docs) (a zip with `opencode.exe`) and put it into `%LocalAppData%\Programs\opencode` or set its path in the settings.
- **Goose**: the chat gives it a profile of its own and does not read what `goose configure` saved. Type the model as `provider/model` and add the provider's key to the environment variables of the engine.
- **Qwen Code**: over ACP it lists only the “OpenAI key” method, so the chat cannot open its browser sign-in (Qwen OAuth) itself. **Sign in** opens a console window with Qwen Code (the confirmation says what to do): choose the Qwen account sign-in in its menu (if the menu is not shown, type `/auth`), finish it in the browser, close the window and press **Check the program**. A key in `OPENAI_API_KEY` works without any of that.
- **Kilo**: without a sign-in it opens a session and then stays silent (its default model is a paid one). **Check the program** reports that it may be waiting for a sign-in; **Sign in** runs `kilo auth login`.
- **Claude**: the chat starts the installed `claude` program unmodified and exchanges messages with it (`-p --input-format stream-json --output-format stream-json`). The sign-in stays in the program: the chat neither reads nor stores its token, and it does not pass it on. **Check the program** shows whose account answers. When `ANTHROPIC_API_KEY` is set, for the computer or in the environment variables of the engine, the program uses the key instead of the account. The program needs to be recent (2.1.248 or newer); an older one gets the advice to run `claude update`.
- **Claude (Agent SDK adapter)**: only the Anthropic Console login is offered, not the one with a claude.ai subscription.

### A saved chat

The built-in agent saves its own history and goes on with it. An external engine keeps the conversation only while its program runs. When a saved chat is opened again, or the program is started anew, the chat puts the saved text in front of the next message: what the user and the agent said and which tools were called. The results of tools and attached files are not saved, so the agent reads the data again. A long chat is shortened to about 100,000 characters: the first message of the user and the newest messages stay. Nothing is sent before the user writes a message.

### Models, effort and limits

The button under the input box shows who answers, the **model** and the **reasoning effort**; its window switches between the providers and the programs found on this computer. With an external engine selected, a button beside it shows the **usage limits** of the account it works with. A model or an effort of the engine in use applies to the next answer and the conversation goes on; it is remembered per engine. Switching to another engine starts a new chat. Only what the engine itself reports is offered: a model without effort levels has no effort row, and an engine that does not tell its limits has no limits button. A program that has never run in the chat offers only its default model until then.

- Opening the model window or the limits starts the program in use if it does not run yet (no message is sent), because only a running engine can tell what it offers. Looking at another program in the window does not start it. The models are remembered in `engine-models.json`, so the list is full before the next start. This start never opens a sign-in in the browser: the window says that a sign-in is needed, and the next message or the settings begin it.
- **Claude**: the models and their efforts come with the answer to `initialize`; `set_model` and `apply_flag_settings` change them in the running conversation. The limits are the answer to `get_usage`, which makes the program ask its own service with its own sign-in: after the start, when the list is opened, and after an answer if they are older than 5 minutes, never more often than every 30 seconds. `rate_limit_event` updates them in between. With an API key or a cloud provider there are no limits to show. A version that does not know these requests is started anew with the choice; it then gets the text of the chat again, without the results of its tools, and the chat says so.
- **ACP engines**: the models come from the legacy `models.availableModels` of `session/new`, or from the session option with the category `model` (`configOptions`), the efforts from the option with the category `thought_level`. A choice uses `session/set_model` or `session/set_config_option`. Programs that offer neither are started with their default model. Limits are shown when the program announces `agentCapabilities.quota` (`quota/status`, still a draft of the protocol).

The button turns yellow from 80% and red from 90% of a limit.

### Updates of the program

The **Updates** tab of the settings compares the program the chat starts with the newest version in the npm registry and offers to install it, after a confirmation that shows the exact command. The chat's own copy (`engines\npm` in its data folder) is installed anew there; another copy of `claude` is updated by its own command `claude update`; other programs have to be updated the way they were installed. The running engine is ended first, since Windows locks its files: an unfinished answer is cut off, and the engine gets the text of the chat again with the next message, without the results of its tools. The confirmation says so. **Check for updates when the chat opens** is off until the user switches it on; it covers the application and the engine.

### Antivirus or company proxy: “self-signed certificate in certificate chain”

An antivirus or a company proxy that inspects secure connections replaces their certificates and installs its own root certificate in Windows. The programs of the catalog that are npm packages (Qwen Code, Gemini CLI, Copilot, Kimi, Cline, Auggie, Kilo and the Claude and Codex adapters) run on Node.js, which trusts only its own bundle of certificate authorities and ignores the Windows store, so the program fails with `Connection error. (cause: SELF_SIGNED_CERT_IN_CHAIN …)`. It can happen at random: Kaspersky was seen replacing about two of three new connections, a program retries, and only a request whose every attempt was replaced fails. A one-message check passes, a longer conversation does not.

- The chat starts such programs with `NODE_USE_SYSTEM_CA=1`, which makes Node.js trust what Windows trusts. It needs Node.js 22.19 or newer (24 is fine); an older Node.js ignores the variable. The checking of certificates stays on. A value of `NODE_USE_SYSTEM_CA` that you set yourself (for the computer, or in the environment variables of the program in the settings, for example `0` to switch this off) is left as it is.
- **Check the program** opens six secure connections (handshake only, no data) to each host the program's service uses (Qwen Code: `api.qwen.ai`, `chat.qwen.ai`; the npm registry when the catalog names none; an https address in an environment variable such as `OPENAI_BASE_URL` is tested first) with the Node.js and the environment the program will get. When some of them fail the certificate check, it shows a warning under the result: the way out is a newer Node.js, or `NODE_EXTRA_CA_CERTS` with the path to the root certificate (PEM) of the antivirus or the proxy in the program's environment variables. When the Node.js is new enough but `NODE_USE_SYSTEM_CA` is not 1 (the user or the computer set it to 0), the warning says to switch it on instead. It says so also when Node.js already looks into the Windows store and still fails (the root is missing there).
- The same advice is added to a certificate error that the program reports during a conversation or as its answer to the test message.

### Not installed: running through npx

For entries that have an npm package, **If the program is not installed, run it through npx** starts `npx -y <package>` instead. It is **off by default**: it downloads and runs code from the npm registry on first use, which many companies do not allow. An explicit path in the settings is never silently replaced by npx.

### What the chat does and does not restrict

OpenCode and Goose are configured by the chat to be isolated (own configuration and data folder, no shell, no files).

**Claude** is confined by its command line. It keeps the user's sign-in, but for the chat it starts without its own tools (files, commands, network), without the user's and the project's settings, instructions, hooks, commands and MCP servers, and it does not save the conversation in its own history. It gets the chat's prompt and the application's tools through `nic-bridge`. Every tool call comes to the chat first: a call of anything that is not a tool of the application is refused, and changes are confirmed with the application's own card. **Double confirmation** adds a question before every changing call.

The other catalog programs run with the user's own profile, because their sign-in and configuration live there. So:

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
      "loginArguments": ["login"],
      "authMethods": ["agent-login"],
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
| `loginArguments` | Arguments of the program's own console sign-in (`login`, `auth login`). **Sign in** offers it when the program has no usable ACP method. Plain arguments only |
| `loginInteractive` | `true`: the program has no login command; **Sign in** starts it without arguments in a console window (its own screen signs the user in) |
| `hosts` | Host names (no scheme or port) of the program's service. **Check the program** tests the certificates of these hosts: an antivirus can replace the certificates of one host and leave the npm registry alone. Not set: `registry.npmjs.org` |
| `loginNote` | What to do in that window (shown in the confirmation before it opens) |
| `authMethods` | The ACP sign-in method ids the chat may run. Not set: all; an empty list: none (the console command above is used) |

An entry with a problem is skipped and the reason is shown on the settings page; the other entries still load.

## For hosts

- `ChatHostBuilder.StandardModules()` includes the `accounts` module. If sign-in in a browser is not allowed in your product, register the modules you want one by one with `.Module(...)` instead of calling `StandardModules()`; without `accounts` the button does not appear and nothing listens on a local port.
- Compile out the command-line agents entirely with `NicWithExternalEngines=false`; the settings window then shows only the built-in agent and no engine code is in the assembly.
- An engine module can implement `IEngineCatalog` (remembered models, the check for a newer program), and its connection `IEngineControls` (model, effort and limits of the running engine). Both are optional: without them the buttons do not appear or a choice means a new start.
- All texts are English keys translated through `Loc`; the catalog hints are translated at display time. Entries from `engines.json` are shown as written.
- Tests that cover this: `tests/NetIntelligentChat.Core.Tests/ConnectionsTests.cs` (catalog, launcher, profile, per-engine settings, ACP sign-in against the fake engine in `tests/NetIntelligentChat.FakeEngine`, the OpenRouter flow against a real loopback receiver), `LiveFindingsTests.cs` (what the real programs were found to do: their actual sign-in method lists, sessions that open without a sign-in, models as a session option, Windows launch details) and `EngineInstallerTests.cs`; `ClaudeTests.cs` (the `claude` message stream against a fake program) and `EngineInventoryTests.cs` (the search for installed programs).
- Live checks on a real computer: `tools/CliLive` (a console program built on the chat's own launcher, probe, sign-in and ACP connection: `list`, `probe`, `chat`, `mcp`) and the scripts in `tools/cli-live`. See [testing](testing.md).
