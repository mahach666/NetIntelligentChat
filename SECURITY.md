# Security policy

## How to report a vulnerability

Do not open a public issue and do not publish the details before the fix.

Open the **Security** tab of this repository and choose **Report a vulnerability**. The report is visible only to the maintainer.

Please include:

- the affected version of the package and the host application;
- a description of the problem and its possible consequences;
- steps to reproduce or a code sample.

Do not attach real passwords, API keys, tokens or customer data.

## What you will get

We will acknowledge the report, assess it and keep you informed about the fix. The time depends on the complexity of the problem and is not guaranteed.

## Supported versions

Fixes are released for the latest published version.

## What the chat protects, and what it does not

The chat keeps writes behind a confirmation card, files and the network off by default, secrets encrypted with DPAPI and out of logs, and it names everything the agent reads as data, not instructions. The chat's own MCP endpoint for external agents is off by default, binds to `127.0.0.1` only and refuses foreign `Host` headers and browser `Origin` requests; every call still goes through the tool provider and the confirmation cards of the chat. **Loopback is not authentication:** while the endpoint is on, any local process (and any other user on a shared machine, such as a terminal server) can reach it and call the read tools without a card; in a mode without cards, write tools are open to those callers too. The listener accepts at most 16 connections at once (the rest get a best-effort 503 or are closed) and runs tool calls one at a time on background threads (a queued call waits at most 5 seconds and then gets a busy error; a socket error cancels the wait, while a half-closed client still receives the response). A tool source (`IChatToolSource`) runs in the application's process with the application's rights; it is code you trust, not a sandboxed plug-in (see [docs/extensibility.md](docs/extensibility.md#trust)). A report about a way around one of these protections is in scope. `CodeModeToolProvider` is an optional wrapper that executes model-written JavaScript in a Jint interpreter with no filesystem, network, environment, process or CLR access and with `eval`/`new Function` disabled, while every call inside the script still goes through the wrapped `IMcpToolProvider`, its access mode and confirmation cards; it limits statements, time, memory, tool calls and result size (`docs/code-mode.md`). It does not make a trusted tool provider untrusted: do not expose secrets through tool results.
