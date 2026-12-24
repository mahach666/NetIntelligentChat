# Window design

The window is built in code (no XAML for the windows). The styles live in `src/NetIntelligentChat.Wpf/Theme/Theme.xaml`, the palettes and the theme in `Theme/ChatTheme.cs`, the scales in `UiKit.cs` (the class `Ui`). Below are the principles it follows and how it is checked. The review of the interface used the approaches of the Impeccable and Hallmark kits (guidance for AI assistants that lay out web sites; their checking tools work on HTML and CSS in a browser and do not apply to WPF, so the rules were applied by hand and the check is done with screenshots and a contrast script).

## Principles

1. **One material.** Cool neutral colours with a light tint (to sit well in the Pilot interface), thin lines instead of shadows (a shadow only on popups), one accent colour. The accent means an action, focus or the selected item and does not colour anything else: inline code is the text colour, not blue.
2. **Hierarchy is made of size and colour, not weight.** The `Ui` scale: 11, 12, 13, 14, 16, 20, 24 (before, six almost identical sizes from 11.5 to 14). Monospace `Ui.Code` is 12.5. `SemiBold` is used only for headings and the selected item.
3. **Do not wrap everything in cards.** A tool call is a line without a frame, the suggestions on the empty screen are lines without frames, and there are no badges "database, model, mode" (all of that is already in the header and under the input box). A frame stays on what needs a decision (the confirmation card), on the input box and on data (code, a table).
4. **No stock tricks.** No icon in a tile above a heading, no "sparkling AI star" on the model button, no coloured stripe on the edge of a card (the confirmation card is marked by the backing of its header), no grid of identical cards.
5. **Contrast.** The text colours `Text`, `Muted` and `Faint` are at least 4.5:1 on every backing of both themes (six backings: Bg, Surface, Raised, Bubble, CodeBg, Hover). Before: `Faint` was 2.6:1 on the light and 3.4:1 on the dark theme, and it set the time, the model, the group names, the hints and the status line. CI holds the check (see below), so the palette can be changed freely.
6. **Focus is visible.** A focus ring on every button, check box and tab (`FocusRing` in Theme.xaml). WPF draws it only for keyboard control, like `:focus-visible`. The ring colour is set directly (#3B82F6, at least 3:1 on both themes) because the adorner layer does not see the chat's dictionary.
7. **Motion is restrained and can be switched off.** A new conversation item fades in over 180 ms (ease-out, a 6 px shift); the waiting dots and the call pulse blink. If Windows has animation off (`SystemParameters.ClientAreaAnimation`, which is also the case in a remote session), everything stands still. The UI snapshots switch motion off too (`Ui.Animations = false`).
8. **Honest indicators.** The dot by the project name is green only if the chat is allowed in it, otherwise amber. The line under the input box at rest hints at keys instead of repeating "Ready".
9. **The answer text is readable.** The conversation column is 760 px (about 90 characters per line), the line height 22 px at 14 px, the gap between paragraphs 10 px, answers with a table show a real table (markup with a `|---|---|` row), and code has a header (the language and **Copy**).

## Narrow window and focus

- **Width below 720 px** (a Pilot tab in an ordinary, not maximised window): the chat list is hidden by default, the button at the top left opens it over the dimmed conversation, and picking a chat, **New chat**, Esc, a click beside the list or the same button closes it. The choice made in a wide window is kept: opening the list over the conversation does not change it. Before, it took 260 px and about 200 were left for the conversation. The empty screen is not a fixed width: it is up to 560 px and centred, and wraps in a narrow window.
- **A toggle does not move.** The button of the chat list has one icon and one place in every state (docked, over the conversation, hidden), so a second click without moving the mouse undoes the first one. It belongs to the shell and not to the header or the list; the scenarios compare its position and check that nothing covers it.
- **The chat list and the keyboard.** The arrows only walk along the list, Enter or Space opens the chosen chat and moves the focus to the input box.
- **Focus.** The chat shell stands inside an `AdornerDecorator`: the focus ring is drawn in the adorner layer, and the host does not have to provide one (in the live Pilot client the buttons had no ring). After a choice in the **Mode** list or the model window, focus goes to the input box: the next thing to do is to write. Esc and a second click on the button return it to the button, so that Tab does not continue "into nowhere". The **Send** button has a fill for keyboard focus.
- Snapshots: `*-narrow-welcome` (520 px, the list hidden), `*-narrow-overlay` (the list on top) and `*-focus-ring`; the scenarios fail if the list is not hidden in a narrow window or the empty screen is wider than the conversation.

## Settings

- **One edge.** The agent, the tab captions, the pages and the buttons at the bottom stand on the same left and right edge. The scroll bar takes the margin, not the width of the fields. A line above the bottom buttons shows that the page goes on under them.
- **Captions and hints differ.** The caption of a field has the text colour, a hint is small and grey and stands right under the control it explains. A hint says what happens, once; what is common to a section stands at its end.
- **Dependent settings** stand indented under their switch and are disabled while it is off. Their values are kept.
- **Rare things are folded:** the advanced fields of a provider, the local program of an MCP server, the start of an external program (unfolded by itself when the program was not found or was set up by hand).
- **An action stands where it belongs.** **Test the connection** is on the **Model** tab only. A mistake found by **Save** opens the tab with the wrong field and moves the focus to it.
- **Dialogs are the chat's own** (`ConfirmDialog`), not the system message boxes. Where the answer cannot be undone, Enter means **Cancel**.

## Mode, model, effort, language

- **A list instead of a toggle.** **Mode** opens a popup list (`ChoiceMenu`): an icon, a name, a description of one or two lines, a tick by the selected item, the arrows and Enter, Esc closes. Shift+Tab in the input box cycles the mode. The third mode (**No confirmations**) is in the list only if it is allowed (see [hosting](hosting.md)).
- **One button says who answers** (`ModelPicker`): the provider or the program, the model and the effort; in a narrow window only the model. Its window has a search over all models on top, the providers and the agent programs on the left, the models of the one looked at on the right, the effort and the links below. Programs are the ones found on this computer, the ones set up in the settings and the one in use; they stand under the providers by name, without logos.
- **Looking is not choosing.** A click in the left column shows other models and changes nothing: no program is started and no setting is saved. Only a click on a model switches. Between providers the conversation goes on; another engine cannot continue it, so the window says before the choice that a new chat will start.
- **The model window keeps its size**, so nothing moves under the mouse while the user looks around. The effort is a row of dots, one for each level of the model, with **Auto** beside them; a choice applies at once and the window stays open. While the built-in agent is answering, only the effort can be chosen: another model would cut the answer off.
- **The limits of an external engine** have a button of their own (`EngineLimitsMenu`: the limit that ends first on the button, all of them with bars and the time left in the panel). What the engine is doing or why it did not answer stands in the window that was opened, not in the conversation.
- **The effort of the built-in agent** is shown if the model is likely to have a reasoning level judging by its name (o1, o3, o4, gpt-5, gpt-oss, grok-4, gemini-2.5 and newer, and so on), or the user has already chosen one, or "Always show the effort picker under the input box" is on (the **Model** tab). If the provider answers the request with an error about reasoning or effort, the chat repeats the request once without it, says so, and does not send it again.
- **Language** switches on the fly: `ChatView.Relocalize()` rebuilds the shell (the header, the input box, the lists, the captions) and carries over the text and the cursor position in the input box, the search, the state of the side panel, the conversation and the busy state. See [localization](localization.md).

## How to check

- `dotnet build NetIntelligentChat.sln -c Release -warnaserror` and `dotnet test tests/NetIntelligentChat.Core.Tests -c Release` run on Linux too.
- The screenshots are drawn by the CI step "UI snapshots" (`tests/NetIntelligentChat.UiPreview`): the empty screen, a conversation, a long answer with a table and code, the model picker, the settings, a narrow window, the first run, both themes. Look at them after any change to the design.
- The languages are snapshotted by the same scenarios with the language as a prefix (`ru-`, `de-`, `ja-`, …); for Russian the windows are also checked for leftover English (`Untranslated.cs`).
- Contrast is checked by the same CI step (`palette-contrast` in UiPreview): for every pair "text or accent colour on a backing" of the palette the WCAG luminance ratio is at least 4.5:1, otherwise the step fails. The palettes are in `ChatTheme.cs` (`Light`, `Dark`).

## Not checked in a live client

These points do not show in the snapshots and need a look in a real host window: the focus ring on Tab, the dark title bar of the settings window and the dialogs (DWM; before Windows 10 1809 it stays the system one), the mouse wheel over an answer, code and a table (the conversation must scroll), the smooth fade-in of new items, Shift+Tab and the mode list in a real window, the language taken from the host client (for Pilot, `CultureInfo.CurrentUICulture` of the UI thread), effort on real providers, and the **No confirmations** mode at work.
