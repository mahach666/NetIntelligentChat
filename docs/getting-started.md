# Getting started

This page takes you from nothing to a chat window inside your own application. It has three steps: add the chat, describe your application, open the window.

## 1. Add the chat

Choose one of three ways. They give you the same chat; they differ in how the code reaches your application.

### A. NuGet packages (a separate assembly)

```powershell
dotnet add package NetIntelligentChat.Wpf
```

`NetIntelligentChat.Wpf` depends on `NetIntelligentChat.Core`, so one command brings both. The package targets `net48` and `net8.0-windows`; its WPF references flow into your project (on .NET Framework the WPF assemblies are added for you, on .NET 8 your project must target `net8.0-windows`).

Use `NetIntelligentChat.Core` alone for a service or a test project that needs the agent, the providers and the tools but no window (`netstandard2.0`).

### B. NuGet source package (a single assembly)

A plug-in loaded into a bigger application (a Pilot module, a Revit add-in) shares the application's process with other plug-ins. A second assembly with its own Newtonsoft.Json in that process is a classic source of version conflicts, so such hosts keep **one** assembly. The source package compiles the chat into your project:

```powershell
dotnet add package NetIntelligentChat.Sources
dotnet add package Newtonsoft.Json
```

The package brings `Jint` (used by the optional Code Mode gateway) automatically; your project still references `Newtonsoft.Json` itself, the way your application already does. On `net48` the WPF references are added for you; on `net8.0-windows` set `<UseWPF>true</UseWPF>`.

Options go into your project file and are read after the package props:

```xml
<PropertyGroup>
  <!-- Leave the external engines (OpenCode, Goose) out of the build completely. -->
  <NicWithExternalEngines>false</NicWithExternalEngines>
</PropertyGroup>
```

Everything is compiled into your assembly, so no chat DLL is deployed next to it. The one thing that is not compiled in is the bridge for external engines (`nic-bridge.exe`, a separate process): the package copies it to `bridge\` next to your assembly when the engines module is part of the build. Deploy that folder with your module, or set `<NicCopyBridge>false</NicCopyBridge>` if you ship the bridge your own way (from the [release](https://github.com/mahach666/NetIntelligentChat/releases/latest) zip, for example).

### C. A git submodule

Useful when you want to read, patch or pin the chat sources next to your own:

```powershell
git submodule add https://github.com/mahach666/NetIntelligentChat external/NetIntelligentChat
```

In the host project (`net48`, or `net8.0-windows` with `UseWPF`):

```xml
<Import Project="..\external\NetIntelligentChat\build\NetIntelligentChat.props" />
<ItemGroup>
  <PackageReference Include="Newtonsoft.Json" Version="13.0.3" />
  <PackageReference Include="Jint" Version="4.18.2" />
</ItemGroup>
```

`build/NetIntelligentChat.props` compiles the Core and Wpf sources into your project. For a host library without WPF (a `netstandard2.0` project, tests on Linux) import `build/NetIntelligentChat.Core.props` instead: only the core is compiled.

## 2. Describe your application

Three things are yours: a **profile** (the name and the texts), a **surface** (where the chat is shown) and the **tools** (what the model may do in your application).

```csharp
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Tools;
using NetIntelligentChat.Wpf.Hosting;
using Newtonsoft.Json.Linq;

var profile = new ChatProfile
{
    ProductId = "MyApp",                  // the data folder in %LocalAppData%, the salt of the encryption
    AppName = "My application",
    ToolServerName = "myapp",
    SystemPrompt = "You are an assistant inside My application. Get data with the tools.",
};

var host = new ChatHostBuilder(profile, dispatcher)
    .Context(new ChatContext("Project 1", "localhost"))
    .Surface(new WindowSurface(window))
    .Tools(services => new ToolSet(services.Mode, services.Confirmations, services.Log)
        .Read("get_time", "The current date and time.", ToolArgs.Schema(new JObject()),
            (args, ct) => Task.FromResult<object>(DateTime.Now.ToString("s")))
        .Write("add_note", "Adds a note.",
            ToolArgs.Schema(new JObject { ["text"] = ToolArgs.Str("The note text") }, "text"),
            args => new ConfirmationRequest { Title = "add a note", Lines = new[] { "Text: " + ToolArgs.Required(args, "text") } },
            (args, ct) => Task.FromResult<object>(new { ok = true })))
    .StandardModules()
    .Build();
```

`dispatcher` is the UI thread's dispatcher: the chat touches your application's SDK only through it. `ToolSet.Read` tools are always visible; `ToolSet.Write` tools are hidden while the user is in **Read only** mode and, in **Ask first** mode, run only after the user approves a card that shows what will change.

The surface is the one interface you implement. It tells the chat how to show its view:

```csharp
internal sealed class WindowSurface : IChatSurface
{
    private readonly Window _window;
    private bool _open;

    public WindowSurface(Window window)
    {
        _window = window;
        window.Closed += (s, e) => _open = false;
    }

    public bool IsOpen(string title) => _open;
    public void Activate(string title) => _window.Activate();

    public void Open(string title, FrameworkElement view)
    {
        _window.Title = title;
        _window.Content = view;
        _open = true;
        _window.Show();
        _window.Activate();
    }
}
```

In Pilot the surface opens a client tab, in Revit it can dock a pane. The chat only calls it from the UI thread.

## 3. Open the window

```csharp
host.OpenChat();          // from a menu item, a button, a command
// …
host.Dispose();           // when the application closes
```

The first time, the user opens **Settings**, picks a provider template, pastes an API key (or signs in, where the provider offers it), chooses a model and starts talking. Until a model is chosen the chat asks the user to pick one (under the input box or in the settings).

## Try the demo

`src/NetIntelligentChat.Demo` is a complete sample: a plain WPF window and three teaching tools (`get_time`, `list_notes`, `add_note`).

```powershell
dotnet run --project src/NetIntelligentChat.Demo -c Release
```

It also registers a sample **tool source**, so you can see what a plugged-in module looks like in the settings ([extensibility](extensibility.md)).

## Where next

- [Hosting guide](hosting.md): every part of the profile, the modules, the first-run defaults, files for your tools.
- [Localization](localization.md): the interface languages and how your own texts are translated.
- [Extensibility](extensibility.md): tools from other modules of your application, MCP servers.
