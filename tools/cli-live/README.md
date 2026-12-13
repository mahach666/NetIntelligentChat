# Live checks of agent CLIs

Scripts that check, on a real Windows PC, how the engines of the CLI catalog start and answer. They do not use the chat: they talk to each program
with the same ACP messages the chat sends (`acp-probe.mjs`), so a failure here is a failure of the program or of how it is started, not of the chat UI.

1. `01-inventory.ps1` lists Node, npm, git, .NET, Python and the agent CLIs already installed (starts nothing).
2. `02-install.ps1` installs the npm-based CLIs with `npm install -g` (no administrator rights).
3. `03-probe.ps1` runs `acp-probe.mjs` against every installed CLI: `initialize`, `session/new`, and with `-Prompt "text"` one real prompt.

`node acp-probe.mjs [--prompt text] [--timeout seconds] [--cwd dir] [--no-auth-terminal] -- <command> [arguments]` prints one JSON report: steps with timings,
the sign-in methods the program offers, models, the last stderr lines and the start of the answer. A command ending in `.cmd` or `.bat` is started through `cmd.exe`
the way the chat starts it.
