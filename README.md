# NetIntelligentChat

Готовый чат с ИИ-агентом, который встраивается в настольные приложения на .NET: Pilot, Revit и другие. Окно, агент, провайдеры и модели, история, файлы, сеть и расширения MCP общие, а всё, что относится к приложению (инструменты, тексты, имя), хозяин задаёт сам. Лицензия Apache-2.0.

Что внутри:

- **Современное окно WPF** без XAML-файлов: светлая и тёмная тема, список чатов, выбор провайдера и модели под полем ввода, разметка ответов, карточки подтверждения записи.
- **Встроенный агент внутри процесса приложения**: запросы к любому провайдеру с OpenAI-совместимым API (OpenCode Go и Zen, OpenRouter, свой шлюз, локальная модель; в настройках есть готовые шаблоны, для OpenCode чат сам шлёт заголовок `x-opencode-session`, который нужен подписке Go), потоковый ответ, цепочки инструментов. Внешние программы не запускаются.
- **История чатов**, зашифрованная средствами Windows (DPAPI), секреты в настройках тоже.
- **Модули**, которые хозяин включает по одному: файлы, сеть, расширения MCP, правила и команды, внешние движки (OpenCode, Goose по ACP).
- **Режимы доступа списком** (кнопка «Режим» под полем ввода, Shift+Tab переключает по кругу): «Только чтение» (по умолчанию), «С подтверждением» (каждое изменение идёт через карточку в окне чата) и «Без подтверждений». Третий режим выключен: его должен предложить хозяин (`ChatProfile.OfferUnattendedWrites`) и разрешить пользователь в настройках, а сам режим между запусками не запоминается.
- **Уровень рассуждения (effort)** модели: кнопка «Effort» под полем ввода у моделей, которые его поддерживают (Auto, Low, Medium, High, Max); в настройках можно показывать её для всех моделей.
- **Язык интерфейса**: русский и английский. По умолчанию берётся язык хозяина (для Pilot это язык клиента), иначе язык Windows; вручную выбирается в «Настройки → Общее» и применяется сразу, без потери беседы и текста в поле ввода.

## Подключение к своему приложению

Репозиторий подключается подмодулем git, исходники собираются в сборку хозяина одним файлом (нет второй сборки с чужой версией Newtonsoft.Json в общем AppDomain, нет лишних файлов рядом).

```
git submodule add https://github.com/mahach666/NetIntelligentChat external/NetIntelligentChat
```

В csproj хозяина (net48 или net8.0-windows с `UseWPF`):

```xml
<Import Project="..\external\NetIntelligentChat\build\NetIntelligentChat.props" />
<ItemGroup>
  <PackageReference Include="Newtonsoft.Json" Version="13.0.3" />
</ItemGroup>
```

В коде хозяина:

```csharp
var host = new ChatHostBuilder(new ChatProfile
    {
        ProductId = "RevitIntelligentChat",          // папка данных в %LocalAppData%
        AppName = "Revit",
        ToolServerName = "revit",
        SystemPrompt = "Ты ассистент внутри Revit. Данные модели бери инструментами…",
        Branding = new ChatBranding { WelcomeTitle = "Чем помочь в Revit?" /* … */ },
    }, dispatcher)
    .Context(new ChatContext("Проект.rvt", "локально"))
    .Surface(new MySurface())                        // где показать чат: вкладка, окно, панель
    .Tools(services => new ToolSet(services.Mode, services.Confirmations, services.Log)
        .Read("get_selection", "Выбранные элементы", schema, (args, ct) => …)
        .Write("set_parameter", "Меняет параметр", schema, args => new ConfirmationRequest { … }, (args, ct) => …))
    .StandardModules()                               // файлы, сеть, расширения MCP, правила и команды, наборы результатов
    .Build();
host.OpenChat();
```

Подробно: [docs/hosting.md](docs/hosting.md). Принципы оформления и порядок проверки окна: [docs/design.md](docs/design.md). Рабочий пример: [src/NetIntelligentChat.Demo](src/NetIntelligentChat.Demo) (три учебных инструмента, обычное окно).

## Модули

| Модуль | Что даёт | Как выключить |
|---|---|---|
| `files` | Инструменты `fs_*` в разрешённых папках, запись по карточке | Не вызывать `Module(new FilesModule())`: раздела нет в настройках, инструментов нет |
| `web` | Инструмент `web_fetch`, новые узлы подтверждает пользователь | Так же |
| `mcp` | Расширения: серверы MCP по HTTP и (по разрешению) локальные | Так же |
| `content` | Правила и команды (`/имя`) из папок пользователя | Так же |
| `datasets` | Наборы результатов (таблицы s1, s2, …) и инструменты `set_view`, `set_transform`, `set_drop`; с папками из `files` ещё `set_load` и `set_export` (CSV, XLSX, JSON) | Так же |
| `toolsources` | Подключённые модули приложения: другие плагины отдают чату инструменты через `IChatToolSource` и `ChatToolSources.Register(...)`; по умолчанию выключены, включает пользователь ([docs/extensibility.md](docs/extensibility.md)) | Так же |
| `engines` | Внешние движки OpenCode и Goose по ACP, мост `nic-bridge.exe` | Не подключать, а чтобы код не попал в сборку совсем: `<NicWithExternalEngines>false</NicWithExternalEngines>` до `Import` |

`StandardModules()` подключает `files`, `web`, `mcp`, `content`, `datasets` и `toolsources`. Внешние движки подключаются отдельно: `.Module(new ExternalEnginesModule())`. Свой модуль пишется интерфейсами `IToolModule`, `ICommandModule`, `IEngineModule` ([docs/architecture.md](docs/architecture.md)).

## Сборка и тесты

```
dotnet build NetIntelligentChat.sln -c Release -warnaserror
dotnet test tests/NetIntelligentChat.Core.Tests -c Release
```

Тесты ядра идут на Linux и Windows. Окна проверяет на Windows шаг CI «Снимки интерфейса» (см. [docs/testing.md](docs/testing.md)).

## Состав

- `src/NetIntelligentChat.Core`: ядро на netstandard2.0 (агент, провайдеры, история, настройки, MCP, модули).
- `src/NetIntelligentChat.Wpf`: окна WPF (без проекта: подключаются исходниками через `build/NetIntelligentChat.props`).
- `src/NetIntelligentChat.Bridge`: мост stdio ↔ канал для внешних движков.
- `src/NetIntelligentChat.Demo`: пробное приложение.
- `tests/`: тесты ядра, поддельный движок, стенд снимков интерфейса.
