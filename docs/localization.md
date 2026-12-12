# Localization

The chat interface is available in ten languages. English is the source language; every other language, Russian included, is a table of translations.

| Code | Language | Native name |
|---|---|---|
| `en` | English | English |
| `ru` | Russian | Русский |
| `es` | Spanish | Español |
| `pt` | Portuguese (Brazil) | Português (Brasil) |
| `fr` | French | Français |
| `de` | German | Deutsch |
| `it` | Italian | Italiano |
| `zh-Hans` | Chinese (Simplified) | 简体中文 |
| `ja` | Japanese | 日本語 |
| `ko` | Korean | 한국어 |

## How it works

The English text in the code is the key:

```csharp
Loc.T("New chat")                       // a plain text
Loc.F("Found: {0}", count)              // a format string, {0}, {1}… stay in the translation
Loc.K("Context")                        // marks a text that is translated later, where it is shown
```

`Loc.T` returns the text itself for English and its translation from the table for another language. A text without a translation is shown in English, never empty. `Loc.K` is for places where `Loc.T` cannot be called yet because the language is not chosen (a default value of a property): it returns the text as is, and the place that shows the text translates it. The tests count `K` like `T`.

There is **one language per process**: the chat lives inside one application, and every window and tab reads the language from `Loc`. `Loc.Use("de")` switches it and raises `Loc.Changed`; the windows rebuild their captions at once (`ChatView.Relocalize()`), keeping the conversation, the typed text and the cursor position.

The texts the model sees (tool descriptions, tool results, the body of the system prompt) stay in English: that is what models follow best. When the interface is in another language, the system prompt asks the model to answer in that language.

## Choosing the language

The setting is `auto` or one of the codes above. With `auto`, the language is resolved in this order:

1. the user's explicit choice in **Settings → General**,
2. the host application's language (`ChatHostBuilder.HostLanguage(() => "de")`; a code or a culture name such as `de-AT`),
3. the Windows display language,
4. English.

A culture name maps to a language: `ru`, `uk`, `be` and `kk` give Russian (people who use them usually read Russian), every Chinese variant gives Simplified Chinese, and any other language without a translation gives English. An unknown host language is skipped, not treated as English, so Windows can still decide.

The caption of the "follow the host" item in the language list is `ChatBranding.LanguageFollowName` (default "Windows"; a host that is called something else sets it, for example "Like Revit").

## Translating your own texts

The texts you put into the profile (`ChatBranding`, `ChatSuggestion`, `ChatToolGroup` titles and hints, `ProviderPreset.Note`) are translated when they are read. Write them in English and register the translations once, before `Build()`:

```csharp
Loc.Register("ru", new Dictionary<string, string>
{
    ["Ask the agent about notes or the time…"] = "Спросите агента о заметках или времени…",
    ["Notes"] = "Заметки",
});
```

`Register` can be called before or after `Loc.Use`, and the same key overwrites a built-in translation. In your own code use `Loc.T`/`Loc.F` for the texts of your windows. The demo application registers a Russian table this way (`src/NetIntelligentChat.Demo/DemoChat.cs`).

## Adding a language

Adding a language is one new file and three small edits.

1. **Declare it** in `src/NetIntelligentChat.Core/Localization/LanguageCodes.cs`: a `const string` for the code, an entry in `Languages` with the native and the English name (the English name goes to the system prompt), and, if a culture should map to it, a case in `FromCulture`.
2. **Create the table** `src/NetIntelligentChat.Core/Localization/Translations/<Language>.cs`. Copy `Spanish.cs` and translate the values; the keys stay exactly as they are. The file is a collection initializer, `{ "English text", "Translation" }`, grouped by area (branding, interface, settings, tools, windows).
3. **Register it** in the `switch` of `Translations.Build` (`Translations/TranslationTable.cs`).
4. **Run the tests.** The guard tests tell you what is wrong, with the offending keys:

```powershell
dotnet test tests/NetIntelligentChat.Core.Tests -c Release --filter "FullyQualifiedName~Localization"
```

What the tests check in every table:

- **Complete.** Every text that `Loc.T`, `Loc.F` and `Loc.K` ask for in `src` has a translation (the test reads the source files).
- **No leftovers.** The table has no key the code never asks for.
- **No duplicates**, no empty values.
- **Same placeholders.** The `{0}`, `{1}` of the key and of the translation are the same set.
- **Same shape.** Leading and trailing spaces and the number of line breaks are kept.
- **Script.** Only the Russian table may contain Cyrillic; the others may not. This catches a text pasted in the wrong table. (A new language that is written in Cyrillic, such as Ukrainian, needs this rule relaxed in `LocalizationTests.cs`.)

The tests pick the new language up on their own: they run for every entry of `LanguageCodes.Languages`. The CI step "UI snapshots" adds a check from the other side: it builds the windows in English and in the other languages, takes a snapshot of each language and, for Russian, fails when a window shows an English phrase that is not sample data. It also switches the language of a live chat (English to Russian and back) and requires that the typed text and the conversation survive.

When you add a translation, a native speaker's review is worth more than the tests: they cannot tell a stiff phrase from a good one. Keep the buttons short (the layouts are tested with the longest languages, but a button caption that doubles in length wraps), keep the "you" form the language normally uses in software, and keep product terms (MCP, API key, token) as they are.

## For a host that is not translated yet

A host with its own windows can use the same `Loc` class, or leave it alone. The chat works without any host table: your own labels simply stay as you wrote them.
