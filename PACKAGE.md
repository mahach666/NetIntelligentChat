# NetIntelligentChat

An AI chat with tools for your .NET application. One chat window (WPF) and one agent core that you connect to your own application:
you decide which tools the model can call, what it sees, and what needs the user's confirmation.

- **Your tools.** Describe the tools of your application once; the agent calls them. Reading is on by default, every write waits behind a confirmation card.
- **Any model.** OpenAI-compatible providers (OpenRouter, OpenCode, local servers and others), a model picker, and a reasoning-effort setting.
- **MCP and modules.** Connect MCP servers, plug in tools from other modules of the same application, expose the application's tools to other agents over an opt-in loopback MCP endpoint, or add file, web and content tools. For large catalogs, `CodeModeToolProvider` exposes only `search` and `execute` and runs model-written JavaScript against the same tools in a local Jint sandbox, keeping confirmations, access mode and policies.
- **Ten interface languages.** English, Russian, Spanish, Portuguese, French, German, Italian, Chinese (Simplified), Japanese and Korean; the host can add more.
- **Light and dark themes**, keyboard and screen-reader friendly.

## Packages

| Package | What it is |
|---|---|
| `NetIntelligentChat.Core` | The agent, providers, history, tools, modules and languages. `netstandard2.0`, no UI. |
| `NetIntelligentChat.Wpf` | The chat window, the settings window and the host builder. `net48` and `net8.0-windows`; uses `NetIntelligentChat.Core`. |
| `NetIntelligentChat.Sources` | The same code as C# sources that compile into your project, for plug-ins that must ship a single assembly. Use it instead of the two packages above. |
| `NetIntelligentChat.Contracts` | For a plug-in that gives its tools to a chat running in the same application: a few C# source files, no assembly. |

## Give your plug-in's tools to a chat in the same application

Add `NetIntelligentChat.Contracts` and `Newtonsoft.Json` (9.0.1 or later) to the plug-in, implement `IChatToolSource` and register it once at startup:

```csharp
public sealed class ClashTools : IChatToolSource
{
    public string Id => "clash";
    public string Title => "Clashes";
    public string Description => "Results of the clash check.";

    public void DescribeTools(IChatToolBuilder tools) => tools
        .Read("list", "The list of clashes", ToolArgs.Schema(new JObject()),
            (args, ct) => Task.FromResult<object>(Load()));
}

ChatToolSources.Register(new ClashTools());
```

The user switches the module on in the chat settings. Without a chat in the application nothing happens. Projects with `packages.config`
have to add the source files by hand. The rules: <https://mahach666.github.io/NetIntelligentChat/extensibility.html>

## Quick start

```csharp
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Wpf.Hosting;

var profile = new ChatProfile
{
    ProductId = "MyApp",
    AppName = "My application",
    ToolServerName = "myapp",
    SystemPrompt = "You are an assistant inside My application. Be brief.",
};

var host = new ChatHostBuilder(profile, Dispatcher.CurrentDispatcher)
    .Context(new ChatContext("Project 1", "localhost"))
    .Tools(services => new ToolSet(services.Mode, services.Confirmations, services.Log)
        .Read("get_time", "The current time.", ToolArgs.Schema(new JObject()),
            (args, ct) => Task.FromResult<object>(DateTime.Now.ToString("s"))))
    .StandardModules()
    .UseCodeMode() // Optional. Give the built-in agent search and execute for the whole catalog.
    .Build();
```

The full guide, the architecture and how to add a language are on the documentation site:
<https://mahach666.github.io/NetIntelligentChat/>

Source code: <https://github.com/mahach666/NetIntelligentChat>

Licensed under the Apache License 2.0.
