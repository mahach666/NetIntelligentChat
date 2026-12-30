using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Acp;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.Extensibility;
using NetIntelligentChat.Core.Extensions;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.History;
using NetIntelligentChat.Core.Localization;
using NetIntelligentChat.Core.Settings;
using NetIntelligentChat.Core.Tools;
using NetIntelligentChat.Demo;
using NetIntelligentChat.Wpf;
using NetIntelligentChat.Wpf.Hosting;

namespace NetIntelligentChat.UiPreview
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            var output = args.Length > 0 ? args[0] : "ui-preview";
            Directory.CreateDirectory(output);
            Ui.Animations = false; // a frame must not land in the middle of an appearance or a blink
            System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var failures = 0;
            var work = Path.Combine(Path.GetTempPath(), "nic-preview-" + Guid.NewGuid().ToString("N"));

            foreach (var theme in new[] { ThemeModes.Light, ThemeModes.Dark })
            {
                failures += Run(theme + "-welcome", () => Scenarios.Welcome(work, theme, output));
                failures += Run(theme + "-chat", () => Scenarios.Conversation(work, theme, output));
                failures += Run(theme + "-picker", () => Scenarios.Picker(work, theme, output));
                failures += Run(theme + "-settings-model", () => Scenarios.Settings(work, theme, output, "model"));
            }
            failures += Run("theme-auto-follows-host", ThemeAutoFollowsHost);
            failures += Run("attachments", () => Scenarios.Attachments(work, output));
            failures += Run("palette-contrast", PaletteContrast);
            foreach (var theme in new[] { ThemeModes.Light, ThemeModes.Dark })
                failures += Run(theme + "-answer", () => Scenarios.Answer(work, theme, output));
            foreach (var theme in new[] { ThemeModes.Light, ThemeModes.Dark })
            {
                failures += Run(theme + "-confirmation-colors", () => Scenarios.ConfirmationColors(work, theme, output));
                failures += Run(theme + "-confirmation-ids", () => Scenarios.ConfirmationIds(work, theme, output));
            }
            failures += Run("idle-decision", () => Scenarios.ConfirmationLayout(work, output, false));
            failures += Run("busy-decision", () => Scenarios.ConfirmationLayout(work, output, true));
            failures += Run("light-narrow-welcome", () => Scenarios.NarrowWelcome(work, ThemeModes.Light, output));
            failures += Run("dark-narrow-overlay", () => Scenarios.NarrowOverlay(work, ThemeModes.Dark, output));
            failures += Run("settings-beside-host", () => Scenarios.SettingsBesideHost(work, output));
            failures += Run("settings-cancel", () => Scenarios.SettingsCancel(work));
            failures += Run("light-focus-ring", () => Scenarios.FocusRing(work, ThemeModes.Light, output));
            failures += Run("light-narrow", () => Scenarios.Narrow(work, ThemeModes.Light, output));
            failures += Run("dark-narrow", () => Scenarios.Narrow(work, ThemeModes.Dark, output));
            failures += Run("light-setup", () => Scenarios.Setup(work, ThemeModes.Light, output));
            failures += Run("installed-programs", () => Scenarios.InstalledPrograms(work, output));
            failures += Run("dark-settings-access", () => Scenarios.Settings(work, ThemeModes.Dark, output, "access"));
            failures += Run("settings-rules", () => Scenarios.SettingsRules(work));
            failures += Run("de-light-settings-small", () => Scenarios.SettingsSmall(work, ThemeModes.Light, output, "de"));
            failures += Run("light-settings-general", () => Scenarios.Settings(work, ThemeModes.Light, output, "general"));
            // A knowledge base (EzRag): the Extensions tab and the short setup window, in English and in two other languages.
            failures += Run("light-settings-extensions", () => Scenarios.Extensions(work, ThemeModes.Light, output));
            failures += Run("dark-settings-extensions", () => Scenarios.Extensions(work, ThemeModes.Dark, output));
            failures += Run("light-knowledge-base", () => Scenarios.KnowledgeBase(work, ThemeModes.Light, output));
            failures += Run("dark-knowledge-base", () => Scenarios.KnowledgeBase(work, ThemeModes.Dark, output));
            failures += Run("ru-light-knowledge-base", () => Scenarios.KnowledgeBase(work, ThemeModes.Light, output, "ru"));
            failures += Run("de-light-settings-extensions", () => Scenarios.Extensions(work, ThemeModes.Light, output, "de"));
            foreach (var theme in new[] { ThemeModes.Light, ThemeModes.Dark })
            {
                failures += Run(theme + "-modes", () => Scenarios.Modes(work, theme, output, "en"));
            }
            foreach (var theme in new[] { ThemeModes.Light, ThemeModes.Dark })
                failures += Run(theme + "-engine-controls", () => Scenarios.EngineControls(work, theme, output, "en"));
            failures += Run("ru-light-engine-controls", () => Scenarios.EngineControls(work, ThemeModes.Light, output, "ru"));
            failures += Run("engine-choice", () => Scenarios.EngineChoiceIsSaved(work));
            failures += Run("picker-switches", () => Scenarios.PickerSwitches(work));
            failures += Run("picker-keys", () => Scenarios.PickerKeys(work));
            failures += Run("menu-clicks", () => Scenarios.MenuClicks(work));
            failures += Run("picker-long-lists", () => Scenarios.PickerLongLists(work));
            failures += Run("picker-busy", () => Scenarios.PickerWhileAnswering(work, output));
            failures += Run("engine-lists", () => Scenarios.EngineListsStayQuiet(work));
            // Russian interface: snapshots and a check that no phrase stayed in English (except the sample data).
            failures += Run("ru-light-welcome", () => Scenarios.LocalizedWelcome(work, ThemeModes.Light, output, "ru"));
            failures += Run("ru-dark-modes", () => Scenarios.Modes(work, ThemeModes.Dark, output, "ru"));
            failures += Run("ru-light-picker", () => Scenarios.LocalizedPicker(work, ThemeModes.Light, output, "ru"));
            failures += Run("de-light-picker", () => Scenarios.LocalizedPicker(work, ThemeModes.Light, output, "de"));
            failures += Run("ru-light-settings", () => Scenarios.LocalizedSettings(work, ThemeModes.Light, output, "ru"));
            failures += Run("ru-dark-chat", () => Scenarios.LocalizedChat(work, ThemeModes.Dark, output, "ru"));
            // The other languages: snapshots only, to see that the text fits and the glyphs exist
            // (the completeness of every table is checked by the unit tests).
            foreach (var language in LanguageCodes.Languages.Where(l => l.Code != LanguageCodes.English && l.Code != LanguageCodes.Russian))
            {
                var code = language.Code;
                failures += Run(code + "-light-welcome", () => Scenarios.LocalizedWelcome(work, ThemeModes.Light, output, code, check: false));
            }
            failures += Run("de-light-settings", () => Scenarios.LocalizedSettings(work, ThemeModes.Light, output, "de", check: false));
            failures += Run("ja-light-settings", () => Scenarios.LocalizedSettings(work, ThemeModes.Light, output, "ja", check: false));
            // Connections without an API key (sign-in button, command-line agent page): checked in Russian, glanced at in English and in two wide languages.
            failures += Run("ru-light-connections", () => Scenarios.Connections(work, ThemeModes.Light, output, "ru"));
            failures += Run("ru-dark-connections", () => Scenarios.Connections(work, ThemeModes.Dark, output, "ru"));
            failures += Run("en-light-connections", () => Scenarios.Connections(work, ThemeModes.Light, output, "en", check: false));
            failures += Run("de-light-connections", () => Scenarios.Connections(work, ThemeModes.Light, output, "de", check: false));
            failures += Run("ja-light-connections", () => Scenarios.Connections(work, ThemeModes.Dark, output, "ja", check: false));
            failures += Run("language-switch", () => Scenarios.LanguageSwitch(work, output));
            failures += Run("settings-changed-while-busy", () => Scenarios.SettingsChangedWhileBusy(work));
            failures += Run("chat-goes-on", () => Scenarios.ChatGoesOn(work));
            failures += Run("another-chat-opened", () => Scenarios.AnotherChatOpened(work));
            failures += Run("updates", () => Scenarios.Updates(work, output));
            failures += Run("code-mode", () => Scenarios.CodeMode(work));
            failures += Run("external-mcp", () => Scenarios.ExternalMcp(work));
            foreach (var language in new[] { "en", "ru" })
                failures += Run(language + "-connected-modules", () => Scenarios.ConnectedModules(work, output, language));

            app.Shutdown();
            Console.WriteLine(failures == 0 ? "UI-PREVIEW OK" : "UI-PREVIEW FAILED: " + failures);
            return failures == 0 ? 0 : 1;
        }

        /// <summary>"Auto" mode follows the host theme and, when the host gives no answer or fails, takes the Windows theme.</summary>
        private static void ThemeAutoFollowsHost()
        {
            var previous = ChatTheme.HostPrefersDark;
            try
            {
                ChatTheme.HostPrefersDark = () => true;
                ChatTheme.Apply(ThemeModes.Auto);
                if (!ChatTheme.IsDark) throw new InvalidOperationException("The host reported a dark theme, but the chat is light.");
                ChatTheme.HostPrefersDark = () => false;
                ChatTheme.Apply(ThemeModes.Auto);
                if (ChatTheme.IsDark) throw new InvalidOperationException("The host reported a light theme, but the chat is dark.");
                ChatTheme.HostPrefersDark = () => throw new InvalidOperationException("the host did not answer");
                ChatTheme.Apply(ThemeModes.Auto);
                if (ChatTheme.IsDark != ChatTheme.WindowsPrefersDark()) throw new InvalidOperationException("When the host fails, the chat must take the Windows theme.");
                ChatTheme.HostPrefersDark = () => null;
                ChatTheme.Apply(ThemeModes.Auto);
                if (ChatTheme.IsDark != ChatTheme.WindowsPrefersDark()) throw new InvalidOperationException("Without an answer from the host, the chat must take the Windows theme.");
            }
            finally
            {
                ChatTheme.HostPrefersDark = previous;
            }
        }

        /// <summary>
        /// The text colour and the accent colour are readable on every palette surface: a WCAG contrast ratio of at least 4.5:1 (normal text, level AA).
        /// "Faint" used to give 2.6:1 on the light and 3.4:1 on the dark theme; the step now fails if that comes back.
        /// </summary>
        private static void PaletteContrast()
        {
            var surfaces = new[] { "Bg", "Surface", "Raised", "Bubble", "CodeBg", "Hover" };
            var texts = new[] { "Text", "Muted", "Faint", "Accent", "Danger", "Warn", "Success" };
            var problems = new List<string>();
            foreach (var entry in new Dictionary<string, IReadOnlyDictionary<string, string>> { ["light"] = ChatTheme.LightPalette, ["dark"] = ChatTheme.DarkPalette })
            {
                var palette = entry.Value;
                foreach (var surface in surfaces)
                {
                    foreach (var text in texts)
                    {
                        var ratio = Contrast(palette[text], palette[surface]);
                        if (ratio < 4.5)
                            problems.Add(entry.Key + ": " + text + " on " + surface + " " + ratio.ToString("0.00"));
                    }
                }
                // Text on a fill: the caption of the accent button; warning and error on their translucent backings over the background.
                var onAccent = Contrast(palette["AccentText"], palette["Accent"]);
                if (onAccent < 4.5)
                    problems.Add(entry.Key + ": AccentText on Accent " + onAccent.ToString("0.00"));
                foreach (var pair in new[] { new[] { "Warn", "WarnSoft" }, new[] { "Danger", "DangerSoft" }, new[] { "Text", "WarnSoft" } })
                {
                    var soft = Blend(palette[pair[1]], palette["Bg"]);
                    var ratio = Contrast(palette[pair[0]], soft);
                    if (ratio < 4.5)
                        problems.Add(entry.Key + ": " + pair[0] + " on " + pair[1] + " " + ratio.ToString("0.00"));
                }
            }
            if (problems.Count > 0)
                throw new InvalidOperationException("Contrast below 4.5:1: " + string.Join("; ", problems));
        }

        private static Color ParseColor(string text) => (Color)ColorConverter.ConvertFromString(text);

        private static string Blend(string soft, string background)
        {
            var top = ParseColor(soft);
            var bottom = ParseColor(background);
            double a = top.A / 255.0;
            Func<byte, byte, int> mix = (t, b) => (int)Math.Round(t * a + b * (1 - a));
            return string.Format("#{0:X2}{1:X2}{2:X2}", mix(top.R, bottom.R), mix(top.G, bottom.G), mix(top.B, bottom.B));
        }

        private static double Luminance(Color color)
        {
            Func<byte, double> channel = value =>
            {
                var c = value / 255.0;
                return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
            };
            return 0.2126 * channel(color.R) + 0.7152 * channel(color.G) + 0.0722 * channel(color.B);
        }

        private static double Contrast(string foreground, string background)
        {
            var a = Luminance(ParseColor(foreground));
            var b = Luminance(ParseColor(background));
            return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
        }

        private static int Run(string name, Action scenario)
        {
            try
            {
                scenario();
                Console.WriteLine("ok " + name);
                return 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine("FAIL " + name + ": " + ex);
                return 1;
            }
        }
    }

    internal static class Scenarios
    {
        public static void Updates(string work, string output)
        {
            int checks = 0;
            var parent = new Window { ShowInTaskbar = false };
            var handle = new System.Windows.Interop.WindowInteropHelper(parent).EnsureHandle();
            using var host = new ChatHostBuilder(new ChatProfile(), Dispatcher.CurrentDispatcher)
                .SettingsOwner(handle)
                .DataRoot(Path.Combine(work, Guid.NewGuid().ToString("N")))
                .Protector(new PlainSecretProtector())
                .Tools(s => new ToolSet(s.Mode, s.Confirmations))
                .Updates((manual, token) =>
                {
                    if (!manual) throw new InvalidOperationException("Unexpected automatic check.");
                    checks++;
                    return System.Threading.Tasks.Task.FromResult(new ChatUpdate("Version 1.0.0", "Install 1.0.0?",
                        ct => throw new InvalidOperationException("Must not install during a check.")));
                }).Build();
            var window = new SettingsWindow(host) { Width = 780, Height = 600,
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0 };
            window.ShowTab("updates");
            window.Show();
            Pump();
            Button ActionButton(string id) => Find<Button>(window,
                b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == id);
            Require(new System.Windows.Interop.WindowInteropHelper(window).Owner == handle,
                "Settings lost the native owner of the docked chat.");
            Require(checks == 0 && !host.Settings.CheckHostUpdates, "Automatic checks must be opt-in.");
            var button = ActionButton("CheckHostUpdates");
            Require(button != null, "Update check button is missing.");
            button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Pump();
            Require(checks == 1 && ActionButton("InstallHostUpdate")?.IsVisible == true, "Update offer was not displayed.");
            Capture((FrameworkElement)window.Content, window.ActualWidth, window.ActualHeight,
                Path.Combine(output, "settings-updates.png"), existingWindow: window);
            window.Close();
            parent.Close();
        }

        public static void CodeMode(string work)
        {
            var builder = new ChatHostBuilder(new ChatProfile(), Dispatcher.CurrentDispatcher)
                .DataRoot(Path.Combine(work, Guid.NewGuid().ToString("N")))
                .Protector(new PlainSecretProtector())
                .Tools(s => new ToolSet(s.Mode, s.Confirmations)
                    .Read("get_title", "Title", ToolArgs.Schema(new JObject()),
                        (_, _) => System.Threading.Tasks.Task.FromResult<object>(new JObject { ["title"] = "Example", ["id"] = 9007199254740993L })))
                .UseCodeMode()
                .Module(new NetIntelligentChat.Core.Modules.DataSetsModule());
            using (var host = builder.Build())
            using (var session = (IToolSession)host.BuildBuiltInTools(host.Settings, null, out _))
            {
                session.InitializeAsync(CancellationToken.None).GetAwaiter().GetResult();
                if (host.Tools.ListTools().Single().Name != "get_title")
                    throw new InvalidOperationException("Code Mode changed the external tool catalog.");
                if (!session.ListTools().Select(t => t.Name).SequenceEqual(new[] { "search", "execute" }))
                    throw new InvalidOperationException("Unexpected built-in catalog.");
                var args = new JObject { ["code"] = "await sleep(5); const r = await waitFor(() => tools.get_title({})); return [r.title, r.id, describe('set_view').name];" };
                var result = session.CallAsync("execute", args, CancellationToken.None).GetAwaiter().GetResult();
                if (result.IsError || result.Text != "[\"Example\",\"9007199254740993\",\"set_view\"]")
                    throw new InvalidOperationException("Code Mode did not include both providers: " + result.Text);
            }
        }

        public static void Attachments(string work, string output)
        {
            using var host = CreateHost(work, ThemeModes.Light, configured: true);
            var view = new ChatView(host);
            var reply = new AssistantMessage { GoalReply = true };
            reply.AppendText("Checked\n[GOAL_");
            reply.AppendText("DONE]");
            reply.Complete();
            if (reply.Text != "Checked")
                throw new InvalidOperationException("Goal controls leaked into the answer.");
            Capture(view, 680, 630, Path.Combine(output, "attachments.png"), before: () =>
            {
                var paths = new[] { "двери 1.csv", "wide 2.csv", "last 3.csv" }
                    .Select(name => Path.Combine(work, new string('a', 72) + name)).ToArray();
                var quoted = string.Join(" ", paths.Select(item => "\"" + item + "\""));
                if (quoted.Length <= 259 || !AttachmentReader.ParsePaths(quoted).SequenceEqual(paths) ||
                    !AttachmentReader.ParsePaths(string.Join("\r\n", paths)).SequenceEqual(paths))
                    throw new InvalidOperationException("A long file list was truncated.");
                foreach (var bad in new[] { quoted.TrimEnd('"'), quoted + " garbage", "C:relative.txt", @"\relative.csv",
                    @"\\?\C:\test.csv", @"C:\test.csv:stream", @"\\.\C:\test.csv", @"\\server\pipe\test.csv", string.Join("\n", Enumerable.Repeat(paths[0], 7)) })
                {
                    try
                    {
                        AttachmentReader.ParsePaths(bad);
                        throw new InvalidOperationException("Invalid path list accepted.");
                    }
                    catch (InvalidDataException error) when (error.Message.Length > 0) { continue; }
                }
                var longFile = Environment.GetEnvironmentVariable("NIC_LONG_CSV_FIXTURE");
                if (!string.IsNullOrEmpty(longFile) && (longFile.Length <= 260 ||
                    !System.Text.Encoding.UTF8.GetString(AttachmentReader.ReadFile(longFile)).Contains("6039")))
                    throw new InvalidOperationException("Long path fixture was not read.");
                var path = Path.Combine(work, "doors.csv");
                File.WriteAllText(path, "id,width\n42,900");
                if (view.PasteFiles(new DataObject(DataFormats.UnicodeText, "normal paste")))
                    throw new InvalidOperationException("Plain text paste intercepted.");
                if (!view.PasteFiles(new DataObject(DataFormats.FileDrop, new[] { path })))
                    throw new InvalidOperationException("File drop not handled.");
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var send = Find<Button>(view, b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == UiIds.Send);
                while (!send.IsEnabled && watch.Elapsed < TimeSpan.FromSeconds(10))
                    Pump();
                if (!send.IsEnabled || !view.PreviewInput.Equals(""))
                    throw new InvalidOperationException("An attachment without a question should be sendable.");
                var bitmap = BitmapSource.Create(32, 32, 96, 96, PixelFormats.Bgra32, null, new byte[4096], 128);
                if (!view.PasteFiles(new DataObject(DataFormats.Bitmap, bitmap)))
                    throw new InvalidOperationException("Image paste not handled.");
                watch.Restart();
                while (!send.IsEnabled && watch.Elapsed < TimeSpan.FromSeconds(15))
                    Pump();
                if (Find<TextBlock>(view, t => t.Text.StartsWith("Clipboard.png")) == null)
                    throw new InvalidOperationException("No pasted image.");
                view.PreviewSetInput("/goal Check the door widths");
            });
            var fixture = Environment.GetEnvironmentVariable("NIC_PDF_FIXTURES");
            if (string.IsNullOrEmpty(fixture))
                return;
            foreach (var file in new[] { "cyrillic-3p.pdf", "scan-2p.pdf" })
            {
                var path = Path.Combine(fixture, file);
                var bytes = File.ReadAllBytes(path);
                var grant = new FolderGrant { Path = fixture };
                var tools = new FileTools(() => new FolderPolicy(new[] { grant }), new WriteModeSwitch(),
                    host, 4096, null, new ImageFilePreview());
                var data = new JObject { ["path"] = path, ["offset"] = 2 };
                var result = tools.CallAsync("fs_read", data, CancellationToken.None).GetAwaiter().GetResult();
                if (result.IsError || result.Images.Count != 1 || (int)JObject.Parse(result.Text)["page"] != 2)
                    throw new InvalidOperationException("fs_read PDF failed: " + result.Text);
                data["offset"] = 100;
                if (!tools.CallAsync("fs_read", data, CancellationToken.None).GetAwaiter().GetResult().IsError)
                    throw new InvalidOperationException("An invalid page was accepted.");
                var pages = WindowsDocument.PagesAsync(file, bytes, 1, 2).GetAwaiter().GetResult();
                if (pages.Count != 2 || pages.Any(p => p.Image.Data.Length < 100) ||
                    (file.StartsWith("cyrillic") && !pages.Any(p => p.Text.Any(ch => ch >= 'А' && ch <= 'я'))))
                    throw new InvalidOperationException("PDF extraction failed.");
                Console.WriteLine(file + " text lengths " + string.Join(",", pages.Select(p => p.Text?.Length ?? 0)));
            }
        }

        public static void Welcome(string work, string theme, string output)
        {
            var host = CreateHost(work, theme, configured: true);
            var view = new ChatView(host);
            Capture(view, 1280, 820, Path.Combine(output, theme + "-welcome.png"));
        }

        /// <summary>First start: no provider is set up, the empty screen offers to open the settings.</summary>
        public static void Setup(string work, string theme, string output)
        {
            var host = CreateHost(work, theme, configured: false);
            var view = new ChatView(host);
            Capture(view, 1280, 820, Path.Combine(output, theme + "-setup.png"));
        }

        /// <summary>
        /// Agent programs found on this computer: buttons on the first screen, marks in the Agent list, the page of the installed claude program. The programs are empty
        /// files in a folder of PATH; a real computer may have more of them, so only what these files must give is checked.
        /// </summary>
        public static void InstalledPrograms(string work, string output)
        {
            var folder = Path.Combine(work, "programs");
            Directory.CreateDirectory(folder);
            foreach (var name in new[] { "claude.cmd", "codex.cmd", "gemini.cmd" })
                File.WriteAllText(Path.Combine(folder, name), "");
            var path = Environment.GetEnvironmentVariable("PATH");
            Environment.SetEnvironmentVariable("PATH", folder + Path.PathSeparator + path);
            try
            {
                foreach (var language in new[] { "en", "ru" })
                {
                    var host = CreateHost(work, ThemeModes.Light, configured: false, language: language);
                    var view = new ChatView(host);
                    var shell = new Window { Width = 1280, Height = 820, WindowStyle = WindowStyle.None, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, Content = view };
                    shell.Show();
                    Button Offer(string id) => Find<Button>(view, b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == UiIds.UseEngine(id));
                    WaitUntil(() => Offer("claude-code") != null, "The first screen does not offer the installed claude program.");
                    Require(Offer("gemini") != null && Offer("codex") == null, "The first screen must offer the programs that can answer right away, not the one that needs an adapter.");
                    Capture(view, 1280, 820, Path.Combine(output, language + "-light-setup-programs.png"), existingWindow: shell);
                    Click(Offer("claude-code"));
                    Pump();
                    Require(host.Settings.EngineId == "claude-code", "The button of an installed program does not choose it.");
                    Require(Offer("claude-code") == null, "The card of the first start stays after a program was chosen.");
                    shell.Content = null;
                    shell.Close();

                    var window = new SettingsWindow(host) { Width = 780, Height = 900, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0 };
                    window.ShowTab("model");
                    window.Show();
                    var list = Find<ComboBox>(window, box => System.Windows.Automation.AutomationProperties.GetAutomationId(box) == UiIds.SettingsEngine);
                    string NameOf(string id) => list.Items.Cast<KeyValuePair<string, string>>().Single(e => e.Key == id).Value;
                    WaitUntil(() => NameOf("claude-code") == Loc.F("{0} (installed)", "Claude"), "The Agent list does not mark the installed program.");
                    Require(NameOf("codex") == Loc.F("{0} (installed, needs an adapter)", "Codex (OpenAI)"), "The Agent list does not tell that Codex needs an adapter: " + NameOf("codex"));
                    Require((string)list.SelectedValue == "claude-code", "The chosen engine was lost when the list was filled again.");
                    Require(list.Items.Cast<KeyValuePair<string, string>>().Take(4).Any(e => e.Key == "claude-code"), "The installed programs are not at the top of the list.");
                    Capture((FrameworkElement)window.Content, window.ActualWidth, window.ActualHeight, Path.Combine(output, language + "-light-settings-claude.png"), existingWindow: window);
                    list.SelectedValue = "codex";
                    Pump();
                    Capture((FrameworkElement)window.Content, window.ActualWidth, window.ActualHeight, Path.Combine(output, language + "-light-settings-codex.png"), existingWindow: window);
                    window.Close();
                }
            }
            finally
            {
                Environment.SetEnvironmentVariable("PATH", path);
            }
        }

        /// <summary>
        /// Modules of the application: the chat tells about a new one, the user switches it on in the settings, and from then on an external engine gets its tools.
        /// The module is slow, and nothing it does may run on the UI thread. The chat's own MCP server for other agents does not hand the module's tools out.
        /// </summary>
        public static void ConnectedModules(string work, string output, string language)
        {
            var registry = new ChatToolSourceRegistry();
            var clash = new SlowSource("clash", "Clashes", "Results of the clash check: numbers, categories and levels of the elements.");
            registry.Register(clash);
            var broken = new SlowSource("broken", "Broken module", "Fails on purpose.") { Error = new InvalidOperationException("no database") };
            registry.Register(broken);
            var engine = new RecordingEngine();
            using var host = new ChatHostBuilder(new ChatProfile { AppName = "Example" }, Dispatcher.CurrentDispatcher)
                .Surface(new PreviewSurface())
                .DataRoot(Path.Combine(work, Guid.NewGuid().ToString("N")))
                .Protector(new PlainSecretProtector())
                .Defaults(() => new ChatSettings { EngineId = RecordingEngine.EngineId, Language = language, Theme = ThemeModes.Light })
                .Tools(s => new ToolSet(s.Mode, s.Confirmations)
                    .Read("get_title", "Title", ToolArgs.Schema(new JObject()), (_, _) => System.Threading.Tasks.Task.FromResult<object>("Example"))
                    .Read("clash_list", "The application's own", ToolArgs.Schema(new JObject()), (_, _) => System.Threading.Tasks.Task.FromResult<object>("own")))
                .Module(engine)
                .Module(new NetIntelligentChat.Core.Modules.ToolSourcesModule(registry))
                .Build();
            var view = new ChatView(host);
            var shell = new Window { Width = 900, Height = 700, WindowStyle = WindowStyle.None, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, Content = view };
            shell.Show();
            Pump();
            bool Shows(string text) => Untranslated.Texts(view).Any(pair => pair.Value.Contains(text));
            void Ask(string text, int connections)
            {
                view.PreviewSetInput(text);
                Pump();
                Click(Button(view, UiIds.Send));
                WaitUntil(() => engine.Connections.Count == connections && engine.Connections[connections - 1].Prompts.Count == 1, "The message did not reach the engine: " + text);
                Require(engine.Connections[connections - 1].Prompts[0].Contains(text), "The engine got another text.");
                Require(view.PreviewInput == "", "The sent text stayed in the input box.");
            }

            Ask("first question", 1);
            Require(clash.Calls == 0, "A module that is switched off was asked for its tools.");
            Require(!engine.Contexts[0].HostTools.ListTools().Any(t => t.Name == "clash_count"), "A module that is switched off gave its tools to the engine.");
            WaitUntil(() => Shows(Loc.F("Module “{0}” offers its tools to the chat. If you trust it, switch it on in the settings (Access).", "Clashes")), "The chat did not tell about the new module.");

            var window = new SettingsWindow(host) { Width = 780, Height = 760, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0 };
            window.ShowTab("access");
            window.Show();
            CheckBox Box(string id) => Find<CheckBox>(window, b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == UiIds.SettingsToolSource(id));
            WaitUntil(() => Box("clash") != null && Box("broken") != null, "The settings do not list the modules.");
            Require(Box("clash").IsChecked == false, "A new module must be off.");
            Box("clash").IsChecked = true;
            Box("broken").IsChecked = true;
            Capture((FrameworkElement)window.Content, window.ActualWidth, window.ActualHeight, Path.Combine(output, language + "-light-settings-modules.png"), existingWindow: window);
            Click(Button(window, UiIds.SettingsSave));
            window.Close();
            Require(host.Settings.IsToolSourceEnabled("clash"), "The choice was not saved.");
            var saved = host.Settings.Clone(); // the window offers only the engines of the real engines module
            saved.EngineId = RecordingEngine.EngineId;
            host.ApplySettings(saved);

            Ask("second question", 2);
            Require(clash.Calls == 1, "The module was not asked once: " + clash.Calls);
            Require(clash.WindowAlive == true, "The window did not respond while the module was asked for its tools.");
            var tools = engine.Contexts[1].HostTools;
            Require(ReferenceEquals(tools, engine.Contexts[0].HostTools), "The engine tools must be one object for all connections.");
            Require(tools.ListTools().Select(t => t.Name).SequenceEqual(new[] { "get_title", "clash_list", "clash_count" }), "Unexpected engine tools: " + string.Join(", ", tools.ListTools().Select(t => t.Name)));
            Require(tools.CallAsync("clash_list", new JObject(), CancellationToken.None).GetAwaiter().GetResult().Text == "own", "A module took the name of an application tool.");
            Require(tools.CallAsync("clash_count", new JObject(), CancellationToken.None).GetAwaiter().GetResult().Text == "7", "The module's tool did not answer.");
            Require(engine.Contexts[1].SystemPrompt.Contains("clash_"), "The system prompt does not name the module.");
            Require(!host.Tools.ListTools().Any(t => t.Name == "clash_count"), "The application's own set, which other agents can get over MCP, holds a module's tool.");
            WaitUntil(() => Shows(Loc.F("Module “{0}” is not connected: {1}", "Broken module", "no database")), "The chat did not tell that a module does not work.");
            Require(Shows(Loc.F("Some tools of the modules are hidden because the application has tools with the same names: {0}", "clash_list")), "The chat did not tell about the hidden tool.");
            Capture(view, 900, 700, Path.Combine(output, language + "-light-modules-chat.png"), existingWindow: shell);

            // Switched off in the settings: the tools are gone at once, also for the connection that is still open.
            var off = host.Settings.Clone();
            off.SetToolSource("clash", false, null);
            host.ApplySettings(off);
            Require(!tools.ListTools().Any(t => t.Name == "clash_count"), "A module that was switched off kept its tools.");
            shell.Close();
        }

        private sealed class SlowSource : IChatToolSource
        {
            public SlowSource(string id, string title, string description)
            {
                Id = id;
                Title = title;
                Description = description;
            }

            public string Id { get; }
            public string Title { get; }
            public string Description { get; }
            public Exception Error { get; set; }
            public int Calls { get; private set; }

            /// <summary>Whether the UI thread went on working while the module described its tools.</summary>
            public bool? WindowAlive { get; private set; }

            private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;

            public void DescribeTools(IChatToolBuilder tools)
            {
                Calls++;
                Thread.Sleep(300);
                WindowAlive = !_ui.CheckAccess() && _ui.InvokeAsync(() => { }).Task.Wait(TimeSpan.FromSeconds(5));
                if (Error != null)
                    throw Error;
                tools.Read("count", "How many", ToolArgs.Schema(new JObject()), (_, _) => System.Threading.Tasks.Task.FromResult<object>("7"))
                    .Read("list", "The list", ToolArgs.Schema(new JObject()), (_, _) => System.Threading.Tasks.Task.FromResult<object>("module"));
            }
        }

        /// <summary>An external engine that only remembers what it was given.</summary>
        /// <summary>A saved chat reaches an agent program that never saw it, and the conversation survives a switch of the application to another document.</summary>
        public static void ChatGoesOn(string work)
        {
            var engine = new RecordingEngine();
            using var host = new ChatHostBuilder(new ChatProfile { AppName = "Example" }, Dispatcher.CurrentDispatcher)
                .Surface(new PreviewSurface())
                .DataRoot(Path.Combine(work, Guid.NewGuid().ToString("N")))
                .Protector(new PlainSecretProtector())
                .Defaults(() => new ChatSettings { EngineId = RecordingEngine.EngineId, Language = "en", AllowedDatabases = "Tower; Family" })
                .Context(new ChatContext("Tower", null))
                .Tools(s => new ToolSet(s.Mode, s.Confirmations))
                .Module(engine)
                .Build();
            host.UsePreviewHistory(new SampleHistory());
            var view = new ChatView(host);
            bool Shows(string text) => Untranslated.Texts(view).Any(pair => pair.Value.Contains(text));
            void Send(string text)
            {
                view.PreviewSetInput(text);
                Pump();
                Click(Button(view, UiIds.Send));
                Pump();
            }

            view.OpenChat("sample-open");
            Require(Shows("gets the text of this chat"), "the opened chat does not say what the agent will know");
            Send("Go on");
            WaitUntil(() => engine.Connections.Count == 1 && engine.Connections[0].Prompts.Count == 1 && !view.PreviewIsBusy, "the message was not sent");
            var told = engine.Connections[0].Prompts[0];
            Require(told.Contains("Call the supplier") && told.EndsWith("Go on"), "the program was not told the saved chat: " + told);

            var talk = view.PreviewTranscriptCount;
            host.SetContext(new ChatContext("Family", null));
            Pump();
            Require(view.PreviewTranscriptCount == talk && Shows("Family") && !Shows("Tower"), "the switch to another document changed the conversation or not the header");
            Send("And here");
            WaitUntil(() => engine.Connections[0].Prompts.Count == 2 && !view.PreviewIsBusy, "the conversation did not go on after the switch");
            Require(engine.Connections.Count == 1 && engine.Connections[0].Prompts[1] == "And here", "the agent was started anew after the switch");

            host.SetContext(new ChatContext("Secret", null));
            Pump();
            Send("Read it");
            Require(engine.Connections[0].Prompts.Count == 2 && !view.PreviewIsBusy, "a message was sent in a document the chat is not allowed in");
        }

        /// <summary>A chat that was opened and not continued must not leave its history to the chat opened after it.</summary>
        public static void AnotherChatOpened(string work)
        {
            var host = CreateHost(work, ThemeModes.Light, configured: true);
            var history = new SampleHistory();
            history.Load("sample-open").AgentHistory = new Newtonsoft.Json.Linq.JArray(new JObject { ["role"] = "user", ["content"] = "of the first chat" });
            host.UsePreviewHistory(history);
            var view = new ChatView(host);
            view.OpenChat("sample-open");
            Require(view.PreviewHasHistoryToRestore, "the history of the built-in agent is not taken over");
            view.OpenChat("sample-answer");
            Require(!view.PreviewHasHistoryToRestore, "the history of the chat opened before stayed");
        }

        private sealed class RecordingEngine : IEngineModule
        {
            public const string EngineId = "goose";
            public string Id => "recording-engine";
            public List<EngineModuleContext> Contexts { get; } = new List<EngineModuleContext>();
            public List<Connection> Connections { get; } = new List<Connection>();
            public bool Handles(string engineId) => engineId == EngineId;

            public IAgentConnection CreateConnection(EngineModuleContext context)
            {
                Contexts.Add(context);
                Connections.Add(new Connection());
                return Connections[Connections.Count - 1];
            }

            public sealed class Connection : IAgentConnection
            {
                public List<string> Prompts { get; } = new List<string>();
                public string DisplayName => "Recording";
                public bool IsStarted { get; private set; }

                public System.Threading.Tasks.Task StartAsync(CancellationToken cancellation)
                {
                    IsStarted = true;
                    return System.Threading.Tasks.Task.CompletedTask;
                }

                public System.Threading.Tasks.Task<string> PromptAsync(string text, CancellationToken cancellation)
                {
                    Prompts.Add(text);
                    return System.Threading.Tasks.Task.FromResult("end_turn");
                }

                public void Cancel() { }
                public void Stop() => IsStarted = false;
                public string Diagnostics() => "";
                public void Dispose() { }
            }
        }

        private static void WaitUntil(Func<bool> done, string problem)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            while (!done())
            {
                Require(watch.Elapsed < TimeSpan.FromSeconds(20), problem);
                System.Threading.Thread.Sleep(20);
                Pump();
            }
        }

        /// <summary>
        /// The chat's own MCP server for external agents: off by default, starts from the setting, serves the application's tools through the chat
        /// provider (read-only mode hides write tools), stops when the setting is switched off and starts again from the saved setting on the next host.
        /// </summary>
        public static void ExternalMcp(string work)
        {
            var root = Path.Combine(work, Guid.NewGuid().ToString("N"));
            var host = DemoChat.Create(Dispatcher.CurrentDispatcher, new PreviewSurface(), root, "Warehouse-2025", new PlainSecretProtector());
            var port = FreePort();
            var endpoint = "http://127.0.0.1:" + port + "/mcp";
            try
            {
                if (host.ExternalMcpEndpoint != null)
                    throw new InvalidOperationException("The external MCP server must be off by default.");
                var settings = host.Settings.Clone();
                settings.ExternalMcp.Enabled = true;
                settings.ExternalMcp.Port = port;
                host.ApplySettings(settings);
                if (host.ExternalMcpEndpoint != endpoint)
                    throw new InvalidOperationException("Expected " + endpoint + ", got " + (host.ExternalMcpEndpoint ?? "null") + " (" + (host.ExternalMcpError ?? "no error") + ")");
                using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) })
                using (var client = new McpClient(new HttpMcpTransport(http, new Uri(endpoint), null), "ui-preview"))
                {
                    client.InitializeAsync(CancellationToken.None).GetAwaiter().GetResult();
                    if (client.ServerName != host.Profile.ToolServerName)
                        throw new InvalidOperationException("Unexpected server name " + client.ServerName);
                    var tools = client.ListToolsAsync(CancellationToken.None).GetAwaiter().GetResult();
                    if (!tools.Any(t => t.Name == "get_time"))
                        throw new InvalidOperationException("The read tool get_time is missing: " + string.Join(", ", tools.Select(t => t.Name)));
                    if (tools.Any(t => t.Name == "add_note"))
                        throw new InvalidOperationException("Write tools must stay hidden in Read only mode.");
                    var result = client.CallToolAsync("get_time", new JObject(), CancellationToken.None).GetAwaiter().GetResult();
                    if (result.IsError || string.IsNullOrWhiteSpace(result.Text))
                        throw new InvalidOperationException("get_time failed: " + result.Text);
                }
                var off = host.Settings.Clone();
                off.ExternalMcp.Enabled = false;
                host.ApplySettings(off);
                if (host.ExternalMcpEndpoint != null)
                    throw new InvalidOperationException("The endpoint must stop when the setting is switched off.");
                var again = host.Settings.Clone();
                again.ExternalMcp.Enabled = true;
                host.ApplySettings(again);
                if (host.ExternalMcpEndpoint != endpoint)
                    throw new InvalidOperationException("The server did not restart on the same port: " + (host.ExternalMcpError ?? "no endpoint"));
            }
            finally
            {
                host.Dispose();
            }

            // The enabled setting was saved: the next host starts the server by itself, before the chat window is opened.
            var next = DemoChat.Create(Dispatcher.CurrentDispatcher, new PreviewSurface(), root, "Warehouse-2025", new PlainSecretProtector());
            try
            {
                if (next.ExternalMcpEndpoint != endpoint)
                    throw new InvalidOperationException("A saved enabled setting must start the server on the next host: " + (next.ExternalMcpError ?? "no endpoint"));
            }
            finally
            {
                next.Dispose();
            }
        }

        private static int FreePort()
        {
            var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        /// <summary>A long answer with a heading, lists, code and a table, scrolled to the top: how the text itself looks, not the tail of the conversation.</summary>
        public static void Answer(string work, string theme, string output)
        {
            var host = CreateHost(work, theme, configured: true, answer: true);
            var view = new ChatView(host);
            view.OpenChat("sample-answer");
            view.PreviewSetInput("");
            view.PreviewRefreshList();
            Capture(view, 1280, 900, Path.Combine(output, theme + "-answer.png"), before: () => view.PreviewScrollTop());
        }

        /// <summary>
        /// The card of a write that draws in a colour (remarks on a document): a swatch stands in front of every colour written in the lines as #RRGGBB / #AARRGGBB,
        /// in the two-column lines and in a long plain line, and the other lines stay as they were. The colour of each swatch is checked, not only that it exists.
        /// </summary>
        public static void ConfirmationColors(string work, string theme, string output)
        {
            var host = CreateHost(work, theme, configured: true);
            var view = new ChatView(host);
            view.OpenChat("sample-open");
            view.PreviewSetInput("");
            var request = new ConfirmationRequest
            {
                Title = "Draw remarks: 5",
                Lines = new[]
                {
                    "Remarks: 5 in documents: 2",
                    "“Supply contract”: highlight “burned” p. 1, color #FFFF00 (yellow) — Typo in the word",
                    "“Supply contract”: underline “Pilot” p. 2, color #FF0000 (red)",
                    "“Site plan”: rectangle p. 1, color #FF8C00 (orange) — Check the opening",
                    "“Site plan”: ellipse p. 1, color #FFFFFF (white), second round: #80008000",
                    "“Reinforced concrete structures of the main building, volume 3”: strikeout “1,5” p. 4, color #FF1493 (pink)",
                },
            };
            _ = view.RequestConfirmationAsync(request, TimeSpan.FromMinutes(5), CancellationToken.None);
            view.PreviewBusy();
            Capture(view, 1100, 640, Path.Combine(output, theme + "-confirmation-colors.png"), before: () =>
                CheckSwatches(view, "#FFFFFF00", "#FFFF0000", "#FFFF8C00", "#FFFFFFFF", "#80008000", "#FFFF1493"));
        }

        /// <summary>The card of a host where <c>#392205</c> is the id of an element: ids get no swatch, in both kinds of lines; the colours next to them do.</summary>
        public static void ConfirmationIds(string work, string theme, string output)
        {
            var host = CreateHost(work, theme, configured: true);
            host.Profile.HashNumbersAreIds = true;
            var view = new ChatView(host);
            view.OpenChat("sample-open");
            view.PreviewSetInput("");
            var request = new ConfirmationRequest
            {
                Title = "Arrange annotations: 2 moves",
                Lines = new[]
                {
                    "Remaining annotation-model: #892581 / #531143",
                    "#392205 450x200 at (20398.841, 37910.952, 94.172) mm",
                    "“Supply air” → #E64B35 (24 elements)",
                    "Override: color #FF000000, view #12345678",
                },
            };
            _ = view.RequestConfirmationAsync(request, TimeSpan.FromMinutes(5), CancellationToken.None);
            view.PreviewBusy();
            Capture(view, 1100, 640, Path.Combine(output, theme + "-confirmation-ids.png"), before: () => CheckSwatches(view, "#FFE64B35", "#FF000000"));
        }

        private static void CheckSwatches(ChatView view, params string[] expected)
        {
            var swatches = new List<Border>();
            CollectSwatches(view, swatches);
            var colors = swatches.Select(border => ((SolidColorBrush)border.Background).Color.ToString()).ToArray();
            if (!colors.SequenceEqual(expected))
                throw new InvalidOperationException("The swatches of the confirmation card are wrong: " + string.Join(" ", colors) + ", expected " + string.Join(" ", expected));
        }

        public static void ConfirmationLayout(string work, string output, bool busy)
        {
            using var host = CreateHost(work, ThemeModes.Light, configured: true);
            var view = new ChatView(host);
            view.OpenChat("sample-open");
            view.PreviewAdd(new Border { Height = 1100 });
            Capture(view, 720, 600, Path.Combine(output, busy ? "busy-decision.png" : "idle-decision.png"), before: () =>
            {
                if (busy) view.PreviewBusy();
                view.PreviewScrollTop();
                Pump();
                var task = view.RequestConfirmationAsync(new ConfirmationRequest { Title = "Test decision" },
                    TimeSpan.FromMinutes(1), CancellationToken.None);
                Pump();
                var status = Find<TextBlock>(view, t => t.Text == Loc.T("Waiting for your decision."));
                var id = busy ? UiIds.Reject : UiIds.Approve;
                var button = Find<Button>(view, b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == id);
                if (button == null || status == null)
                    throw new InvalidOperationException("The confirmation or waiting hint is missing.");
                var bounds = button.TransformToAncestor(view).TransformBounds(new Rect(button.RenderSize));
                if (bounds.Top < 0 || bounds.Bottom > view.ActualHeight)
                    throw new InvalidOperationException("The decision button is outside the viewport.");
                button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                var expected = busy ? Loc.T("The agent is answering… Esc to stop") : Loc.T("Enter to send, Shift+Enter for a new line");
                var watch = System.Diagnostics.Stopwatch.StartNew();
                while ((!task.IsCompleted || status.Text != expected) && watch.Elapsed < TimeSpan.FromSeconds(3))
                    Pump();
                if (!task.IsCompleted || task.Result != (busy ? ConfirmationDecision.Rejected : ConfirmationDecision.Approved) || status.Text != expected)
                    throw new InvalidOperationException("The decision or footer was not updated: " + status.Text);
            });
        }

        private static void CollectSwatches(DependencyObject root, List<Border> found)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is Border border && System.Windows.Automation.AutomationProperties.GetAutomationId(border) == UiIds.ColorSwatch)
                    found.Add(border);
                CollectSwatches(child, found);
            }
        }

        public static void Narrow(string work, string theme, string output)
        {
            var host = CreateHost(work, theme, configured: true);
            var view = new ChatView(host);
            FillConversation(view);
            Capture(view, 860, 760, Path.Combine(output, theme + "-narrow.png"), before: () =>
            {
                if (view.PreviewSidebarMode() != "docked")
                    throw new InvalidOperationException("In an 860 px window the chat list must stand on the left, but it is: " + view.PreviewSidebarMode());
            });
        }

        /// <summary>A narrow window (the Pilot tab in an ordinary, not maximised window): the chat list is hidden, the empty screen is not cropped.</summary>
        public static void NarrowWelcome(string work, string theme, string output)
        {
            var host = CreateHost(work, theme, configured: true);
            var view = new ChatView(host);
            Capture(view, 520, 640, Path.Combine(output, theme + "-narrow-welcome.png"), before: () =>
            {
                if (view.PreviewSidebarMode() != "hidden")
                    throw new InvalidOperationException("In a 520 px window the chat list must be hidden, but it is: " + view.PreviewSidebarMode());
                if (!view.PreviewWelcomeFits())
                    throw new InvalidOperationException("The empty screen is wider than the visible area of the conversation: its edges are cropped.");
            });
        }

        /// <summary>A narrow window with the chat list opened by the button: it lies over the conversation and does not squeeze it.</summary>
        public static void NarrowOverlay(string work, string theme, string output)
        {
            var host = CreateHost(work, theme, configured: true);
            var view = new ChatView(host);
            FillConversation(view);
            view.PreviewRefreshList();
            Capture(view, 520, 640, Path.Combine(output, theme + "-narrow-overlay.png"), before: () =>
            {
                ClickSidebarInPlace(view, "overlay");
                ClickSidebarInPlace(view, "hidden");
                ClickSidebarInPlace(view, "overlay");
                // Esc closes the list as well, and the focus returns to the button.
                var search = Find<TextBox>(view, box => System.Windows.Automation.AutomationProperties.GetAutomationId(box) == UiIds.ChatSearch);
                search.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(view), 0, Key.Escape) { RoutedEvent = Keyboard.KeyDownEvent });
                Require(view.PreviewSidebarMode() == "hidden", "Esc did not hide the chat list.");
                ClickSidebarInPlace(view, "overlay");
            });

            // In a wide window the same button hides and shows the list at the side.
            view = new ChatView(host);
            Capture(view, 1000, 640, Path.Combine(output, theme + "-sidebar-hidden.png"), before: () =>
            {
                ClickSidebarInPlace(view, "hidden");
                ClickSidebarInPlace(view, "docked");
                ClickSidebarInPlace(view, "hidden");
            });
        }

        /// <summary>The button of the chat list must stay under the cursor: a second click without moving the mouse undoes the first one.</summary>
        private static void ClickSidebarInPlace(ChatView view, string expected)
        {
            var button = Button(view, UiIds.Sidebar);
            var before = button.TranslatePoint(new Point(0, 0), view);
            Click(button);
            Pump();
            Require(view.PreviewSidebarMode() == expected, "The chat list must be " + expected + " after the click, but it is: " + view.PreviewSidebarMode());
            Require(button.TranslatePoint(new Point(0, 0), view) == before, "The button of the chat list moved.");
            var hit = view.InputHitTest(new Point(before.X + button.ActualWidth / 2, before.Y + button.ActualHeight / 2)) as DependencyObject;
            Require(hit != null && (ReferenceEquals(hit, button) || button.IsAncestorOf(hit)), "Something covers the button of the chat list: " + hit);
        }

        private static Button Button(DependencyObject root, string id) =>
            Find<Button>(root, b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == id);

        private static void Click(Button button) =>
            button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

        /// <summary>A chat docked in a native application: the settings window blocks the chat, but not the application.</summary>
        public static void SettingsBesideHost(string work, string output)
        {
            var parent = new Window { ShowInTaskbar = false };
            var handle = new System.Windows.Interop.WindowInteropHelper(parent).EnsureHandle();
            using var host = new ChatHostBuilder(new ChatProfile(), Dispatcher.CurrentDispatcher)
                .SettingsOwner(handle)
                .Surface(new PreviewSurface())
                .DataRoot(Path.Combine(work, Guid.NewGuid().ToString("N")))
                .Protector(new PlainSecretProtector())
                .Tools(s => new ToolSet(s.Mode, s.Confirmations))
                .Build();
            host.OpenChat();
            var view = PreviewSurface.View;
            Capture(view, 420, 700, Path.Combine(output, "settings-beside-host.png"), before: () =>
            {
                view.PreviewOpenSettings("general"); // must return at once
                var window = view.PreviewSettingsWindow;
                Require(window?.IsVisible == true && host.SettingsOpen, "The settings window did not open.");
                Require(IsWindowEnabled(handle), "The settings window blocked the host application.");
                Require((GetWindowLong(new System.Windows.Interop.WindowInteropHelper(window).Handle, -16) & 0x20000) == 0, "The settings window can be minimised.");
                Require(!view.Children[0].IsEnabled && Button(view, UiIds.ShowSettings) != null, "The chat is not covered while the settings are open.");
                Pump();
                var show = Button(view, UiIds.ShowSettings);
                var hit = view.InputHitTest(show.TranslatePoint(new Point(show.ActualWidth / 2, show.ActualHeight / 2), view)) as DependencyObject;
                Require(hit != null && (ReferenceEquals(hit, show) || show.IsAncestorOf(hit)), "The mouse does not reach the button that shows the settings: " + hit);
                view.PreviewOpenSettings("model");
                Require(ReferenceEquals(window, view.PreviewSettingsWindow), "A second settings window opened.");
                // Another language rebuilds the chat; Save does it before the window closes.
                var german = host.Settings.Clone();
                german.Language = "de";
                host.ApplySettings(german);
                Pump();
                Require(!view.Children[0].IsEnabled && Button(view, UiIds.ShowSettings) != null, "A language change uncovered the chat.");

                Click(Button(window, UiIds.SettingsCancel));
                Require(!host.SettingsOpen && view.Children[0].IsEnabled && Button(view, UiIds.ShowSettings) == null, "Cancel did not return to the chat.");
                view.PreviewOpenSettings("general");
                Click(Button(view.PreviewSettingsWindow, UiIds.SettingsSave));
                Require(!host.SettingsOpen && view.Children[0].IsEnabled, "Save did not return to the chat.");
                view.PreviewOpenSettings("general");
                Pump();
            });
            var last = view.PreviewSettingsWindow;
            host.Dispose();
            Require(last != null && !last.IsVisible, "The settings window outlived the chat.");
            parent.Close();
        }

        /// <summary>The same Cancel button in a modal window (hosts without a native owner).</summary>
        public static void SettingsCancel(string work)
        {
            var window = new SettingsWindow(CreateHost(work, ThemeModes.Light, configured: true)) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0 };
            window.Loaded += (s, e) => window.Dispatcher.BeginInvoke(new Action(() => Click(Button(window, UiIds.SettingsCancel))), DispatcherPriority.Background);
            window.ShowDialog();
            Require(!window.IsVisible, "Cancel did not close the modal settings window.");
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool IsWindowEnabled(IntPtr hwnd);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hwnd, int index);

        private sealed class PreviewSurface : IChatSurface
        {
            public static ChatView View { get; private set; }
            public bool IsOpen(string title) => false;
            public void Activate(string title) { }
            public void Open(string title, FrameworkElement view) => View = (ChatView)view;
        }

        /// <summary>The mode button with keyboard focus (a fill). WPF draws the ring around it only for keyboard input, so it may be missing in the snapshot: the real Tab check runs in the client.</summary>
        public static void FocusRing(string work, string theme, string output)
        {
            var host = CreateHost(work, theme, configured: true);
            var view = new ChatView(host);
            Capture(view, 1000, 700, Path.Combine(output, theme + "-focus-ring.png"), before: () =>
                Console.WriteLine("focus-ring: focus on the mode button received = " + view.PreviewFocusModeChip()));
        }

        public static void Conversation(string work, string theme, string output)
        {
            var host = CreateHost(work, theme, configured: true);
            var view = new ChatView(host);
            FillConversation(view);
            view.PreviewRefreshList();
            Capture(view, 1280, 900, Path.Combine(output, theme + "-chat.png"));
        }

        public static void Picker(string work, string theme, string output)
        {
            Capture(PickerPanel(work, theme, "en", "OpenRouter"), 640, 520, Path.Combine(output, theme + "-picker.png"));
            Capture(PickerPanel(work, theme, "en", "Gemini CLI"), 640, 520, Path.Combine(output, theme + "-picker-program.png"));
            Capture(PickerPanel(work, theme, "en", null, "son"), 640, 520, Path.Combine(output, theme + "-picker-search.png"));
        }

        /// <summary>The model window over a conversation with the built-in agent, with two programs on the computer.</summary>
        private static FrameworkElement PickerPanel(string work, string theme, string language, string browse, string search = "")
        {
            var view = new ChatView(CreateHost(work, theme, configured: true, language: language, effortModel: true));
            view.PreviewInstalledEngines("claude-code", "gemini");
            view.OpenChat("sample-open");
            return Holder(view.PreviewModelPicker(browse, search), 640);
        }

        /// <summary>
        /// Looking at another provider or program changes nothing. A model of another provider goes on with the conversation, another engine starts a new chat,
        /// also when the conversation was opened from the list and has no running agent.
        /// </summary>
        public static void PickerSwitches(string work)
        {
            var host = CreateHost(work, ThemeModes.Light, configured: true);
            var saved = 0;
            host.SettingsChanged += (s, e) => saved++;
            var view = new ChatView(host);
            view.PreviewInstalledEngines("claude-code");
            view.OpenChat("sample-open");
            var talk = view.PreviewTranscriptCount;
            var panel = view.PreviewModelPicker();
            Button Named(string name) => Rows(panel).Single(b => System.Windows.Automation.AutomationProperties.GetName(b).StartsWith(name));

            Click(Named("Claude"));
            Require(saved == 0 && host.Settings.EngineId == EngineIds.BuiltIn, "looking at a program chose it");
            Require(Untranslated.Texts(panel).Any(t => t.Value.Contains("answers in a new chat")), "no warning about the new chat");
            Click(Named("OpenRouter"));
            Require(!Untranslated.Texts(panel).Any(t => t.Value.Contains("answers in a new chat")), "a warning although the conversation goes on");

            Click(Named("OpenRouter · openai/gpt-5"));
            Require(host.Settings.ActiveProviderId == "router" && host.Settings.ModelId == "openai/gpt-5", "the model was not chosen");
            Require(view.PreviewTranscriptCount == talk, "the conversation did not go on with another provider");

            view.PreviewPickModel(new ModelChoice { EngineId = "claude-code", Model = "" });
            Require(host.Settings.EngineId == "claude-code", "the program was not chosen");
            Require(view.PreviewTranscriptCount == 1, "another engine did not start a new chat");
            view.PreviewPickModel(new ModelChoice { ProviderId = "go", Model = "kimi-k2" });
            Require(host.Settings.EngineId == EngineIds.BuiltIn && host.Settings.BuiltIn.Id == "go" && host.Settings.ModelId == "kimi-k2", "the way back to a provider");
        }

        public static void Settings(string work, string theme, string output, string tab)
        {
            var host = CreateHost(work, theme, configured: true);
            var window = new SettingsWindow(host) { Width = 780, Height = 760, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0 };
            window.ShowTab(tab);
            window.Show();
            Pump();
            var content = (FrameworkElement)window.Content;
            Capture(content, window.ActualWidth, window.ActualHeight, Path.Combine(output, theme + "-settings-" + tab + ".png"), existingWindow: window);
            window.Close();
        }

        /// <summary>The smallest window with a language of long words: nothing may be cut off or run out of the window.</summary>
        public static void SettingsSmall(string work, string theme, string output, string language)
        {
            var host = CreateHost(work, theme, configured: true, language: language);
            foreach (var tab in new[] { "model", "access", "extensions" })
            {
                var window = new SettingsWindow(host) { Width = 600, Height = 480, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0 };
                window.ShowTab(tab);
                window.Show();
                Pump();
                Capture((FrameworkElement)window.Content, window.ActualWidth, window.ActualHeight, Path.Combine(output, language + "-" + theme + "-settings-small-" + tab + ".png"), existingWindow: window);
                window.Close();
            }
        }

        /// <summary>What depends on a switch is disabled with it but keeps its value, the test of the connection is offered on the model tab only, and a mistake is shown in its place.</summary>
        public static void SettingsRules(string work)
        {
            var window = new SettingsWindow(CreateHost(work, ThemeModes.Light, configured: true)) { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0 };
            window.ShowTab("access");
            window.Show();
            Pump();
            var files = Find<CheckBox>(window, box => System.Windows.Automation.AutomationProperties.GetAutomationId(box) == UiIds.SettingsFilesEnabled);
            var folders = Find<TextBox>(window, box => System.Windows.Automation.AutomationProperties.GetAutomationId(box) == UiIds.SettingsFolders);
            Require(files.FontWeight == FontWeights.Normal, "The page of a tab is bold: it inherits the weight of the selected tab.");
            files.IsChecked = true;
            folders.Text = "relative";
            Pump();
            Require(folders.IsEnabled, "The folders cannot be edited while the access to files is on.");
            files.IsChecked = false;
            Pump();
            Require(!folders.IsEnabled && folders.Text == "relative", "The folders must be disabled with the access to files and keep their text.");
            files.IsChecked = true;

            Require(!Button(window, UiIds.SettingsTest).IsVisible, "The test of the connection is offered on the access tab.");
            window.ShowTab("model");
            Pump();
            Require(Button(window, UiIds.SettingsTest).IsVisible, "The model tab has no test of the connection.");

            // Save with a mistake on another tab: the message is modal, so its button is pressed from the queue.
            string shown = null;
            window.Dispatcher.BeginInvoke(new Action(() =>
            {
                var message = PresentationSource.CurrentSources.Cast<PresentationSource>().Select(source => source.RootVisual).OfType<Window>().Single(w => w != window && w.IsVisible && w.Owner == window);
                shown = Find<TextBlock>(message, text => text.Text.Contains("relative"))?.Text;
                Click(Find<Button>(message, button => button.IsDefault));
            }), DispatcherPriority.Background);
            Click(Button(window, UiIds.SettingsSave));
            Pump();
            Require(shown != null, "The message does not name the wrong folder.");
            Require(window.IsVisible, "The settings with a mistake were saved.");
            AssertSelectedTab(window, Loc.T("Access"), "a wrong folder is shown on the tab with the folders");

            // With the access to files off the same list cannot be corrected, so it must not stop Save.
            files.IsChecked = false;
            Click(Button(window, UiIds.SettingsSave));
            Pump();
            Require(!window.IsVisible, "A list that cannot be edited stopped the saving.");
        }

        /// <summary>The Extensions tab with a knowledge base connected (EzRag): the list, the form with the check button, and the button that opens the short setup.</summary>
        public static void Extensions(string work, string theme, string output, string language = "en")
        {
            var host = CreateHost(work, theme, configured: true, language: language, knowledgeBase: true);
            var window = new SettingsWindow(host) { Width = 780, Height = 1250, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0 };
            window.ShowTab("extensions");
            window.Show();
            Pump();
            var content = (FrameworkElement)window.Content;
            Capture(content, window.ActualWidth, window.ActualHeight, Path.Combine(output, language + "-" + theme + "-settings-extensions.png"), existingWindow: window);

            // The check button is below the fold: press it (nothing listens on localhost:8765 here, so the "cannot be reached" answer shows) and scroll to the result.
            var check = Find<Button>(window, button => System.Windows.Automation.AutomationProperties.GetAutomationId(button) == UiIds.SettingsCheckServer);
            if (check == null)
                throw new InvalidOperationException("The check button of the server form was not found.");
            // The preview pumps the dispatcher by hand and never runs it, so the await in the button handler needs the UI context installed to come back on this thread.
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            check.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            for (var i = 0; i < 100 && !check.IsEnabled; i++)
            {
                Pump();
                Thread.Sleep(100);
            }
            Pump();
            var panel = (Panel)check.Parent;
            ((FrameworkElement)panel.Children[panel.Children.Count - 1]).BringIntoView();
            Pump();
            Capture(content, window.ActualWidth, window.ActualHeight, Path.Combine(output, language + "-" + theme + "-settings-extensions-check.png"), existingWindow: window);
            window.Close();
        }

        private static T Find<T>(DependencyObject root, Func<T, bool> match) where T : DependencyObject
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T found && match(found))
                    return found;
                var deeper = Find(child, match);
                if (deeper != null)
                    return deeper;
            }
            return null;
        }

        /// <summary>The "Add a knowledge base" window: after a check that succeeded (a stand-in for an EzRag server answers) and after one that the server refused.</summary>
        public static void KnowledgeBase(string work, string theme, string output, string language = "en")
        {
            CreateHost(work, theme, configured: true, language: language);
            // No chat window is built here, so the theme is applied by hand like the window would do it.
            ChatTheme.Apply(theme);
            foreach (var accepted in new[] { true, false })
            {
                var http = new HttpClient(new StandInServer(accepted));
                var dialog = KnowledgeBaseDialog.ForPreview(null, () => http, "localhost:8765", "sample-key");
                dialog.WindowStartupLocation = WindowStartupLocation.Manual;
                dialog.Left = -20000;
                dialog.Top = 0;
                dialog.Show();
                Pump();
                KnowledgeBaseSetup.TryNormalizeAddress("localhost:8765", out var address, out _, out _);
                var server = KnowledgeBaseSetup.Create(address, "sample-key");
                var check = KnowledgeBaseSetup.CheckAsync(http, server, CancellationToken.None).GetAwaiter().GetResult();
                if (check.Ok != accepted)
                    throw new InvalidOperationException("The check of the stand-in server gave: " + check.Message);
                dialog.PreviewShow(check);
                Pump();
                // The window's client area, not its Content: the content has margins that a snapshot of it alone would cut off.
                var content = (FrameworkElement)VisualTreeHelper.GetChild(dialog, 0);
                Capture(content, dialog.ActualWidth, dialog.ActualHeight, Path.Combine(output, language + "-" + theme + (accepted ? "-knowledge-base-ok.png" : "-knowledge-base-refused.png")), existingWindow: dialog);
                dialog.Close();
            }
        }

        /// <summary>A stand-in for an EzRag server: answers the MCP handshake and the list of tools, or refuses the key.</summary>
        private sealed class StandInServer : HttpMessageHandler
        {
            private readonly bool _accept;

            public StandInServer(bool accept) => _accept = accept;

            protected override System.Threading.Tasks.Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                if (!_accept)
                    return System.Threading.Tasks.Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.Unauthorized) { Content = new StringContent("") });
                var body = request.Content == null ? "" : request.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                var message = string.IsNullOrWhiteSpace(body) ? new JObject() : JObject.Parse(body);
                var method = (string)message["method"];
                JToken result = null;
                if (method == "initialize")
                    result = JObject.Parse("{\"protocolVersion\":\"2025-06-18\",\"serverInfo\":{\"name\":\"EzRag\"}}");
                else if (method == "tools/list")
                    result = JObject.Parse("{\"tools\":[{\"name\":\"search\"},{\"name\":\"read_file\"},{\"name\":\"list_files\"},{\"name\":\"get_image\"}]}");
                if (result == null)
                    return System.Threading.Tasks.Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.Accepted) { Content = new StringContent("") });
                var json = new JObject { ["jsonrpc"] = "2.0", ["id"] = message["id"], ["result"] = result }.ToString(Newtonsoft.Json.Formatting.None);
                return System.Threading.Tasks.Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent(json, new System.Text.UTF8Encoding(false), "application/json"),
                });
            }
        }

        /// <summary>The "Mode" list under the input box: three modes with descriptions, a tick at the chosen one.</summary>
        public static void Modes(string work, string theme, string output, string language)
        {
            var holder = ModesPanel(work, theme, language);
            Capture(holder, 520, 470, Path.Combine(output, Prefix(language) + theme + "-modes.png"));
            if (language != "en")
                AssertTranslated("modes", language, Untranslated.Texts(holder), () => TextsOf(ModesPanel(work, theme, "en"), 520, 470));
        }

        private static FrameworkElement ModesPanel(string work, string theme, string language)
        {
            var host = CreateHost(work, theme, configured: true, language: language, unattended: true);
            var view = new ChatView(host);
            host.Mode.Set(AccessLevel.Ask);
            return Holder(view.PreviewModeMenu(), 520);
        }

        /// <summary>The model window in another language: the provider in use with its effort, and a program with the warning.</summary>
        public static void LocalizedPicker(string work, string theme, string output, string language)
        {
            foreach (var browse in new[] { "OpenRouter", "Gemini CLI" })
            {
                var holder = PickerPanel(work, theme, language, browse);
                Capture(holder, 640, 520, Path.Combine(output, language + "-" + theme + (browse == "OpenRouter" ? "-picker.png" : "-picker-program.png")));
                AssertTranslated("picker", language, Untranslated.Texts(holder), () => TextsOf(PickerPanel(work, theme, "en", browse), 640, 520));
            }
        }

        /// <summary>An external engine: the button and the limits under the input box, wide and narrow, and their windows.</summary>
        public static void EngineControls(string work, string theme, string output, string language)
        {
            var name = Prefix(language) + theme + "-engine";
            Capture(EngineView(work, theme, language), 1280, 820, Path.Combine(output, name + ".png"));
            Capture(EngineView(work, theme, language), 420, 700, Path.Combine(output, name + "-narrow.png"));
            Capture(Holder(EngineView(work, theme, language).PreviewModelPicker(), 640), 640, 520, Path.Combine(output, name + "-models.png"));
            Capture(Holder(EngineView(work, theme, language).PreviewEngineLimits(), 460), 460, 380, Path.Combine(output, name + "-limits.png"));
        }

        private static ChatView EngineView(string work, string theme, string language)
        {
            var host = CreateHost(work, theme, configured: true, language: language, engine: "claude-code");
            host.SetEngineChoice("claude-code", "opus", "xhigh");
            var view = new ChatView(host);
            view.PreviewEngineState(SampleEngine());
            return view;
        }

        private static EngineState SampleEngine()
        {
            var levels = new[] { "low", "medium", "high", "xhigh", "max" }.Select(e => new EngineChoice { Id = e }).ToArray();
            return new EngineState
            {
                DefaultModelId = "default",
                HasLimits = true,
                LimitsAt = DateTime.UtcNow,
                Models = new[]
                {
                    new EngineModel { Id = "default", Name = "Default (recommended)", Description = "Opus 5.5 with 1M context", Efforts = levels },
                    new EngineModel { Id = "opus", Name = "Opus", Description = "Opus 5.5: most capable for complex work", Efforts = levels },
                    new EngineModel { Id = "sonnet", Name = "Sonnet", Description = "Sonnet 5.5: best for everyday tasks", Efforts = levels },
                    new EngineModel { Id = "haiku", Name = "Haiku", Description = "Haiku 4.5: fastest for quick answers", Efforts = new EngineChoice[0] },
                }.Concat(Enumerable.Range(1, 8).Select(i => new EngineModel { Id = "older-" + i, Name = "Older model " + i, Efforts = levels })).ToArray(),
                Limits = new[]
                {
                    new EngineLimit { Id = "five_hour", Name = Loc.T("5 hours"), UsedPercent = 32, ResetsAt = DateTime.UtcNow.AddMinutes(192) },
                    new EngineLimit { Id = "seven_day", Name = Loc.T("Week"), UsedPercent = 94, ResetsAt = DateTime.UtcNow.AddHours(85), Level = EngineLimitLevel.Critical },
                    new EngineLimit { Id = "seven_day_opus", Name = Loc.F("Week, {0}", "Opus"), UsedPercent = 81, ResetsAt = DateTime.UtcNow.AddHours(85), Level = EngineLimitLevel.Warning },
                },
            };
        }

        /// <summary>A pick is saved at once, without the restart that a change in the settings means; an effort the new model does not have is dropped.</summary>
        public static void EngineChoiceIsSaved(string work)
        {
            var host = CreateHost(work, ThemeModes.Light, configured: true, engine: "claude-code");
            var restarted = false;
            host.SettingsChanged += (s, e) => restarted = true;
            var view = new ChatView(host);
            view.PreviewEngineState(SampleEngine());
            view.PreviewChooseForEngine("opus", null);
            view.PreviewChooseForEngine(null, "max");
            if (host.Settings.ModelId != "opus" || host.Settings.EffortId != "max" || host.Settings.EngineValues("claude-code").EffortId != "max")
                throw new InvalidOperationException("the choice was not saved");
            if (new ChatSettingsStore(host.Paths.SettingsFile, new PlainSecretProtector()).Load().EffortId != "max")
                throw new InvalidOperationException("the choice is not in the file");
            view.PreviewChooseForEngine("haiku", null);
            if (host.Settings.ModelId != "haiku" || host.Settings.EffortId != "")
                throw new InvalidOperationException("an effort the model does not have was kept");
            view.PreviewChooseForEngine("", null);
            if (host.Settings.ModelId != "" || restarted)
                throw new InvalidOperationException("back to the default model, without a restart");
        }

        /// <summary>News of the engine leave the rows of an open list alone, and an engine that cannot be started says so in the list, not in the conversation.</summary>
        public static void EngineListsStayQuiet(string work)
        {
            var view = new ChatView(CreateHost(work, ThemeModes.Light, configured: true, engine: "claude-code"));
            view.PreviewEngineState(SampleEngine());
            var panel = view.PreviewModelPicker();
            var rows = Rows(panel);
            view.PreviewEngineState(SampleEngine());
            if (rows.Length < 12 || !rows.SequenceEqual(Rows(panel)))
                throw new InvalidOperationException("the same models were drawn anew");

            var conversation = Untranslated.Texts(view).ToArray();
            var list = Untranslated.Texts(panel).ToArray();
            view.PreviewAskEngine();
            view.PreviewAskEngine();
            var added = Untranslated.Texts(view).Except(conversation).Where(t => !t.ToString().Contains("[Popup]")).ToArray(); // the other lists show it too
            if (added.Length != 0)
                throw new InvalidOperationException("the problem is in the conversation: " + string.Join(" | ", added));
            if (!Untranslated.Texts(panel).Except(list).Any())
                throw new InvalidOperationException("the problem is not in the list");

            // An error nobody expected must not reach the window of the host, and the engine is asked again the next time.
            var broken = new BrokenEngine();
            using var host = new ChatHostBuilder(new ChatProfile(), Dispatcher.CurrentDispatcher)
                .DataRoot(Path.Combine(work, Guid.NewGuid().ToString("N")))
                .Protector(new PlainSecretProtector())
                .Defaults(() => new ChatSettings { EngineId = RecordingEngine.EngineId })
                .Tools(s => new ToolSet(s.Mode, s.Confirmations))
                .Module(broken)
                .Build();
            view = new ChatView(host);
            panel = view.PreviewModelPicker();
            view.PreviewAskEngine();
            view.PreviewAskEngine();
            if (broken.Asked != 2 || !Untranslated.Texts(panel).Any(t => t.ToString().Contains("the pipe is taken")))
                throw new InvalidOperationException("the list does not tell the problem or waits forever, asked: " + broken.Asked);
        }

        private sealed class BrokenEngine : IEngineModule
        {
            public string Id => "broken-engine";
            public int Asked { get; private set; }
            public bool Handles(string engineId) => engineId == RecordingEngine.EngineId;

            public IAgentConnection CreateConnection(EngineModuleContext context)
            {
                Asked++;
                throw new IOException("the pipe is taken");
            }
        }

        private static Button[] Rows(DependencyObject panel) =>
            LogicalTreeHelper.GetChildren(panel).OfType<DependencyObject>()
                .SelectMany(c => c is Button button ? new[] { button } : Rows(c)).ToArray();

        /// <summary>The model window without a mouse: from the search to the models and to the left column and back, Enter looks at a provider and picks a model.</summary>
        public static void PickerKeys(string work)
        {
            var host = CreateHost(work, ThemeModes.Light, configured: true, effortModel: true);
            var view = new ChatView(host);
            var window = new Window { Width = 640, Height = 520, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Content = Holder(view.PreviewModelPicker(), 640) };
            window.Show();
            try
            {
                window.Activate();
                Pump();
                var search = Descendants(window).OfType<TextBox>().Single();
                if (!search.Focus() || !search.IsKeyboardFocused)
                {
                    Console.WriteLine("picker-keys: NOT CHECKED, the desktop gives no keyboard focus");
                    return;
                }
                void At(string name) => Require(Focused().StartsWith(name), "the focus is at “" + Focused() + "” and not at “" + name + "”");

                Press(Key.Tab);
                At("OpenCode Go");
                Press(Key.Tab);
                At("OpenRouter · ");
                Press(Key.Tab);
                At("Effort: ");
                search.Focus();
                Press(Key.Down);
                At("OpenRouter · openai/gpt-5");
                Press(Key.Down);
                At("OpenRouter · anthropic/claude-sonnet-4.5");
                Press(Key.Left);
                At("OpenRouter (");
                Press(Key.Down);
                At("Local model");
                Press(Key.Enter);
                At("Local model"); // the window was drawn anew, the focus stayed
                Require(host.Settings.BuiltIn.Id == "router", "looking at a provider chose it");
                Press(Key.Up);
                Press(Key.Enter);
                Press(Key.Right);
                At("OpenRouter · openai/gpt-5");
                Press(Key.Down);
                Press(Key.Enter);
                Require(host.Settings.ModelId == "anthropic/claude-sonnet-4.5", "Enter did not pick the model: " + host.Settings.ModelId);

                search.Focus();
                search.Text = "kimi";
                Press(Key.Enter);
                Require(host.Settings.BuiltIn.Id == "go" && host.Settings.ModelId == "kimi-k2", "Enter in the search did not pick the found model: " + host.Settings.ModelId);
            }
            finally
            {
                window.Content = null;
                window.Close();
            }
        }

        /// <summary>
        /// The press that closed a menu does not press the button of this menu: its click would open the menu again. After a choice the focus is in the input box.
        /// The events are raised by hand, because a real press needs the mouse of the desktop.
        /// </summary>
        public static void MenuClicks(string work)
        {
            var view = new ChatView(CreateHost(work, ThemeModes.Light, configured: true));
            var window = new Window { Width = 1000, Height = 700, ShowInTaskbar = false, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Content = view };
            window.Show();
            try
            {
                Pump();
                var input = Find<TextBox>(view, box => System.Windows.Automation.AutomationProperties.GetAutomationId(box) == UiIds.Input);
                foreach (var id in new[] { UiIds.Model, UiIds.EngineLimits, UiIds.Mode })
                {
                    var button = Button(view, id);
                    var popup = ((Panel)((Panel)button.Parent).Parent).Children.OfType<System.Windows.Controls.Primitives.Popup>().Single(p => p.PlacementTarget == button);
                    button.Visibility = Visibility.Visible; // the limits are hidden for the built-in agent
                    Pump();
                    bool Pressed()
                    {
                        button.CaptureMouse(); // before this WPF takes the mouse for absent and its buttons for released
                        button.ReleaseMouseCapture();
                        var keys = new byte[256];
                        keys[1] = 0x80; // the left button is down, for this thread only
                        SetKeyboardState(keys);
                        button.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.MouseDownEvent });
                        var pressed = button.IsPressed;
                        button.ReleaseMouseCapture();
                        SetKeyboardState(new byte[256]);
                        return pressed;
                    }
                    Require(Pressed(), "the first press on " + id + " is lost");
                    popup.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseDownOutsideCapturedElementEvent });
                    Require(!Pressed(), "the press that closed the menu presses " + id);
                    Pump();
                    Require(Pressed(), "the next press on " + id + " is lost");
                }

                foreach (var (id, panel, row) in new[] { (UiIds.Model, view.PreviewModelPicker(), UiIds.ModelItem), (UiIds.Mode, view.PreviewModeMenu(), UiIds.ModeWrite) })
                {
                    Button(view, id).Focus();
                    Require(FocusManager.GetFocusedElement(window) != input, "the focus did not leave the input box");
                    Click(Rows(panel).Last(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == row));
                    Require(FocusManager.GetFocusedElement(window) == input, "after a choice in " + id + " the focus is at " + FocusManager.GetFocusedElement(window));
                }
            }
            finally
            {
                window.Close();
            }
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool SetKeyboardState(byte[] keys);

        /// <summary>Another list starts from its beginning, the list of the provider in use shows the selected model.</summary>
        public static void PickerLongLists(string work)
        {
            var host = CreateHost(work, ThemeModes.Light, configured: true, effortModel: true);
            var settings = host.Settings.Clone();
            foreach (var provider in settings.Providers)
                provider.Models = Enumerable.Range(1, 60).Select(i => provider.Id + "-" + i).ToList();
            settings.ModelId = settings.BuiltIn.LastModel = "router-40";
            host.ApplySettings(settings);
            var panel = new ChatView(host).PreviewModelPicker();
            var window = new Window { Width = 640, Height = 520, ShowInTaskbar = false, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Content = Holder(panel, 640) };
            window.Show();
            try
            {
                Pump();
                Button Named(string name) => Rows(panel).Single(b => System.Windows.Automation.AutomationProperties.GetName(b).StartsWith(name));
                var scroll = Descendants(window).OfType<ScrollViewer>().Single(s => s.IsAncestorOf(Named("OpenRouter · router-40")));
                var top = Named("OpenRouter · router-40").TranslatePoint(new Point(), scroll).Y;
                Require(top >= 0 && top < scroll.ViewportHeight, "the selected model is out of sight: " + top);
                Click(Named("Local model"));
                Pump();
                Require(scroll.VerticalOffset == 0, "another provider starts at " + scroll.VerticalOffset);
                scroll.ScrollToBottom();
                Pump();
                Descendants(window).OfType<TextBox>().Single().Text = "-1";
                Pump();
                Require(scroll.VerticalOffset == 0, "the found models start at " + scroll.VerticalOffset);
            }
            finally
            {
                window.Content = null;
                window.Close();
            }
        }

        /// <summary>While the built-in agent is answering, the effort for the next answer can be chosen, another model cannot: it would cut the answer off.</summary>
        public static void PickerWhileAnswering(string work, string output)
        {
            var host = CreateHost(work, ThemeModes.Light, configured: true, effortModel: true);
            var view = new ChatView(host);
            view.PreviewBusy();
            var panel = view.PreviewModelPicker();
            Require(Rows(panel).Where(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == UiIds.ModelItem).All(b => !b.IsEnabled), "a model can be chosen while the agent is answering");
            Click(Rows(panel).Single(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == UiIds.Effort + "low"));
            Require(host.Settings.GetEffort("router", "openai/gpt-5") == "low", "the effort was not chosen");
            Capture(Holder(panel, 640), 640, 520, Path.Combine(output, "picker-busy.png"));

            view = new ChatView(host);
            view.PreviewInstalledEngines("gemini");
            view.OpenChat("sample-open");
            view.PreviewBusy();
            Require(!Untranslated.Texts(view.PreviewModelPicker("Gemini CLI")).Any(t => t.Value.Contains("answers in a new chat")), "a warning about a choice that cannot be made");
            view = new ChatView(host);
            view.PreviewInstalledEngines("gemini");
            view.PreviewBusy();
            Require(Untranslated.Texts(view.PreviewModelPicker("Gemini CLI", "no-such-model")).Any(t => t.Value == "Nothing found."), "an empty search says nothing");
        }

        private static string Focused() => Keyboard.FocusedElement is DependencyObject element ? System.Windows.Automation.AutomationProperties.GetName(element) : "";

        private static void Press(Key key)
        {
            var source = PresentationSource.FromDependencyObject((DependencyObject)Keyboard.FocusedElement);
            foreach (var routed in new[] { Keyboard.PreviewKeyDownEvent, Keyboard.PreviewKeyUpEvent })
                InputManager.Current.ProcessInput(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = routed });
            Pump();
        }

        private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                yield return child;
                foreach (var inner in Descendants(child))
                    yield return inner;
            }
        }

        /// <summary>The whole chat shell with the row of buttons under the input box (model, reasoning, mode, access) in another language.</summary>
        public static void LocalizedWelcome(string work, string theme, string output, string language, bool check = true)
        {
            var view = WelcomeView(work, theme, language);
            Capture(view, 1280, 820, Path.Combine(output, language + "-" + theme + "-welcome.png"));
            if (check)
                AssertTranslated("welcome", language, Untranslated.Texts(view), () => TextsOf(WelcomeView(work, theme, "en"), 1280, 820));
        }

        private static ChatView WelcomeView(string work, string theme, string language) =>
            new ChatView(CreateHost(work, theme, configured: true, language: language, unattended: true, effortModel: true));

        public static void LocalizedChat(string work, string theme, string output, string language)
        {
            var host = CreateHost(work, theme, configured: true, language: language);
            var view = new ChatView(host);
            FillConversation(view);
            view.PreviewRefreshList();
            Capture(view, 1280, 900, Path.Combine(output, language + "-" + theme + "-chat.png"));
        }

        /// <summary>
        /// Connections without an API key: the Model tab of an OpenRouter provider with the "Sign in with OpenRouter" button, and the External engine tab
        /// with a command-line agent (Gemini): found or not, how to install and sign in, the provider's terms, the Check and Sign in buttons.
        /// </summary>
        public static void Connections(string work, string theme, string output, string language, bool check = true)
        {
            var texts = new List<KeyValuePair<string, string>>();
            var window = OpenConnections(work, theme, language, engine: null);
            var content = (FrameworkElement)window.Content;
            AssertSelectedTab(window, Loc.T("Model"), "the built-in agent opens on its model tab");
            Capture(content, window.ActualWidth, window.ActualHeight, Path.Combine(output, language + "-" + theme + "-settings-signin.png"), existingWindow: window);
            texts.AddRange(Untranslated.Texts(content));
            window.Close();

            // A command-line program is chosen: the model chip (ShowTab("model")) must open its own tab, not leave the built-in provider's page on screen.
            window = OpenConnections(work, theme, language, engine: "gemini");
            content = (FrameworkElement)window.Content;
            AssertSelectedTab(window, Loc.T("External engine"), "with an external program the settings open on its tab");
            Capture(content, window.ActualWidth, window.ActualHeight, Path.Combine(output, language + "-" + theme + "-settings-cli.png"), existingWindow: window);
            texts.AddRange(Untranslated.Texts(content));
            window.Close();
            if (check)
                AssertTranslated("connections", language, texts, () =>
                {
                    var english = new List<KeyValuePair<string, string>>();
                    var twin = OpenConnections(work, theme, "en", engine: null);
                    english.AddRange(Untranslated.Texts((FrameworkElement)twin.Content));
                    twin.Close();
                    twin = OpenConnections(work, theme, "en", engine: "gemini");
                    english.AddRange(Untranslated.Texts((FrameworkElement)twin.Content));
                    twin.Close();
                    return english;
                });
        }

        /// <summary>The settings window must show the tab that fits the chosen engine: its header is marked and its page is on screen.</summary>
        private static void AssertSelectedTab(SettingsWindow window, string expectedHeader, string why)
        {
            var tabs = FindTabs((DependencyObject)window.Content);
            var header = (tabs?.SelectedItem as TabItem)?.Header as string;
            if (header != expectedHeader)
                throw new InvalidOperationException("Settings window: " + why + ", but the selected tab is “" + header + "” instead of “" + expectedHeader + "”.");
        }

        private static TabControl FindTabs(DependencyObject node)
        {
            if (node is TabControl found && System.Windows.Automation.AutomationProperties.GetAutomationId(found) == UiIds.SettingsTabs)
                return found;
            foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
            {
                var inner = FindTabs(child);
                if (inner != null)
                    return inner;
            }
            return null;
        }

        private static SettingsWindow OpenConnections(string work, string theme, string language, string engine)
        {
            var host = CreateHost(work, theme, configured: true, language: language, effortModel: true, engine: engine);
            var window = new SettingsWindow(host) { Width = 780, Height = 900, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0 };
            window.ShowTab("model");
            window.Show();
            Pump();
            return window;
        }

        public static void LocalizedSettings(string work, string theme, string output, string language, bool check = true)
        {
            var texts = new List<KeyValuePair<string, string>>();
            var window = OpenSettings(work, theme, language, "general");
            var content = (FrameworkElement)window.Content;
            Capture(content, window.ActualWidth, window.ActualHeight, Path.Combine(output, language + "-" + theme + "-settings-general.png"), existingWindow: window);
            texts.AddRange(Untranslated.Texts(content));
            window.ShowTab("model");
            Pump();
            Capture(content, window.ActualWidth, window.ActualHeight, Path.Combine(output, language + "-" + theme + "-settings-model.png"), existingWindow: window);
            texts.AddRange(Untranslated.Texts(content));
            window.Close();
            if (check)
                AssertTranslated("settings", language, texts, () =>
                {
                    var english = new List<KeyValuePair<string, string>>();
                    var twin = OpenSettings(work, theme, "en", "general");
                    english.AddRange(Untranslated.Texts((FrameworkElement)twin.Content));
                    twin.ShowTab("model");
                    Pump();
                    english.AddRange(Untranslated.Texts((FrameworkElement)twin.Content));
                    twin.Close();
                    return english;
                });
        }

        private static SettingsWindow OpenSettings(string work, string theme, string language, string tab)
        {
            var host = CreateHost(work, theme, configured: true, language: language, unattended: true);
            var window = new SettingsWindow(host) { Width = 780, Height = 760, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0 };
            window.ShowTab(tab);
            window.Show();
            Pump();
            return window;
        }

        /// <summary>Switching the language in a running chat: the shell is rebuilt, the typed text and the conversation stay, and the way back works the same.</summary>
        public static void LanguageSwitch(string work, string output)
        {
            var host = CreateHost(work, ThemeModes.Light, configured: true, language: "en");
            var view = new ChatView(host);
            view.OpenChat("sample-open");
            view.PreviewSetInput("message draft");
            var items = view.PreviewTranscriptCount;
            Pump();
            var english = Untranslated.Texts(view);

            var russian = host.Settings.Clone();
            russian.Language = "ru";
            host.ApplySettings(russian);
            Pump();
            Require(view.PreviewInput == "message draft", "the typed text was lost when the language changed: \"" + view.PreviewInput + "\"");
            Require(view.PreviewTranscriptCount >= items, "the conversation lost messages when the language changed");
            var changed = Untranslated.Texts(view);
            var remaining = Untranslated.Unchanged(english, changed, SampleData).Where(line => !IsConversationData(line)).ToList();
            Require(remaining.Count == 0, "English text is left after the language changed:\n" + string.Join("\n", remaining));
            Require(changed.Select(pair => pair.Value).Except(english.Select(pair => pair.Value)).Count() > 10, "the interface did not change to the new language");

            var back = host.Settings.Clone();
            back.Language = "en";
            host.ApplySettings(back);
            Pump();
            Require(view.PreviewInput == "message draft", "the typed text was lost when the language changed back");
            var again = Untranslated.Texts(view).Select(pair => pair.Value).ToList();
            var missing = english.Where(pair => !IsConversationData(pair.Key)).Select(pair => pair.Value).Distinct().Where(text => !again.Contains(text)).ToList();
            Require(missing.Count <= 3, "the interface did not return to English:\n" + string.Join("\n", missing));
        }

        /// <summary>
        /// The settings are saved while the agent is answering: the answer is cut off and the blinking dots must go. They used to stay in the conversation
        /// (blinking forever, above the notice) because the chat forgot the element without taking it out of the transcript.
        /// </summary>
        public static void SettingsChangedWhileBusy(string work)
        {
            var host = CreateHost(work, ThemeModes.Light, configured: true, language: "en");
            var view = new ChatView(host);
            view.OpenChat("sample-open");
            view.PreviewBusy();
            Pump();
            Require(view.PreviewIsBusy, "the chat did not show that the agent is working");
            Require(view.PreviewThinkingCount == 1, "while the agent works there must be one set of blinking dots, but there are " + view.PreviewThinkingCount);

            var changed = host.Settings.Clone();
            changed.ModelId = "another-model";
            host.ApplySettings(changed);
            Pump();
            Require(!view.PreviewIsBusy, "the chat still shows the agent as working after the settings changed");
            Require(view.PreviewThinkingCount == 0, "the blinking dots stayed in the conversation after the answer was interrupted: " + view.PreviewThinkingCount);

            // A second round: another work and another change must not leave a trace either.
            view.PreviewBusy();
            Pump();
            Require(view.PreviewThinkingCount == 1, "the dots did not come back for the next answer");
            changed = host.Settings.Clone();
            changed.ModelId = "yet-another-model";
            host.ApplySettings(changed);
            Pump();
            Require(view.PreviewThinkingCount == 0, "the blinking dots stayed in the conversation after the second interruption: " + view.PreviewThinkingCount);
        }

        private static void Require(bool condition, string message)
        {
            if (!condition)
                throw new InvalidOperationException(message);
        }

        private static string Prefix(string language) => language == "en" ? "" : language + "-";

        private static Border Holder(FrameworkElement panel, double width)
        {
            var holder = new Border { Padding = new Thickness(30), Width = width };
            holder.SetResourceReference(Border.BackgroundProperty, "Bg");
            ChatTheme.Attach(holder);
            holder.Child = panel;
            return holder;
        }

        /// <summary>Sample data (chat titles, project, provider name) and brand names: they are the same in every interface language.</summary>
        private static readonly HashSet<string> SampleData = new HashSet<string>(new[]
        {
            "Warehouse-2025", "Local model", "AI chat", "Show my notes and add a reminder", "What time is it now?",
            "Compare two notes and suggest which to do first", "Prepare the task list for the week from my notes",
            "What to check before sending the drawings", "A very long chat title", "What do I have this week", "message draft",
        }.Concat(ProviderPreset.All.Select(preset => preset.Name)).Concat(CliCatalog.BuiltIn.Select(engine => engine.Name)));

        /// <summary>The conversation rows of the sample (user messages and answers): this is chat content, not the shell.</summary>
        private static bool IsConversationData(string line) => line.StartsWith("ChatView/AdornerDecorator/Grid/Grid/ScrollViewer/");

        /// <summary>The texts of a view built in English: the shell is shown in an off-screen window so that the templates are realised.</summary>
        private static List<KeyValuePair<string, string>> TextsOf(FrameworkElement content, double width, double height)
        {
            var window = new Window
            {
                Width = width, Height = height, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, Content = content,
            };
            window.Show();
            Pump();
            content.UpdateLayout();
            Pump();
            var texts = Untranslated.Texts(content);
            window.Content = null;
            window.Close();
            return texts;
        }

        private static void AssertTranslated(string name, string language, IEnumerable<KeyValuePair<string, string>> translated, Func<List<KeyValuePair<string, string>>> english)
        {
            var same = Untranslated.Unchanged(english(), translated, SampleData).Where(line => !IsConversationData(line)).ToList();
            if (same.Count > 0)
                throw new InvalidOperationException("Phrases left in English in the " + language + " interface (" + name + "):\n" + string.Join("\n", same));
        }

        // ---- data ----

        private static ChatHost CreateHost(string work, string theme, bool configured, bool answer = false, string language = "en", bool unattended = false, bool effortModel = false, string engine = null, bool knowledgeBase = false)
        {
            var root = Path.Combine(work, Guid.NewGuid().ToString("N"));
            var profile = DemoChat.Profile();
            var paths = ChatPaths.ForLocalAppData(root, profile.ProductId);
            paths.EnsureCreated();
            var settings = new ChatSettings { Theme = theme, Language = language, AllowUnattendedWrites = unattended, EngineId = engine ?? EngineIds.BuiltIn };
            settings.Providers.Clear();
            if (configured)
            {
                settings.Providers.Add(new BuiltInAgentSettings
                {
                    Id = "go", Name = "OpenCode Go", BaseUrl = "https://opencode.ai/zen/go/v1", LastModel = "glm-4.6",
                    Models = new List<string> { "glm-4.6", "kimi-k2", "qwen3-coder", "deepseek-v3.2" },
                });
                settings.Providers.Add(new BuiltInAgentSettings
                {
                    Id = "router", Name = "OpenRouter", BaseUrl = "https://openrouter.ai/api/v1",
                    Models = new List<string> { "anthropic/claude-sonnet-4.5", "openai/gpt-5", "google/gemini-2.5-pro" },
                });
                settings.Providers.Add(new BuiltInAgentSettings { Id = "local", Name = "Local model", BaseUrl = "http://127.0.0.1:11434/v1" });
                settings.ActiveProviderId = "go";
                settings.ModelId = "glm-4.6";
                if (effortModel)
                {
                    settings.ActiveProviderId = "router";
                    settings.ModelId = "openai/gpt-5";
                    settings.SetEffort("router", "openai/gpt-5", "high");
                }
                if (settings.EngineId != EngineIds.BuiltIn)
                {
                    // Saved like the settings window saves it: the flat model belongs to the external engine (empty until the user picks one),
                    // the built-in provider keeps its own last model.
                    settings.Providers.First(provider => provider.Id == settings.ActiveProviderId).LastModel = settings.ModelId;
                    settings.ModelId = "";
                }
                if (knowledgeBase)
                {
                    var server = new McpServerSetting { Name = "ezrag", Url = "http://localhost:8765/mcp", Confirm = McpConfirm.ReadOnlyAuto, KnowledgeBase = true };
                    server.Headers.Add(new EnvVarSetting { Name = "Authorization", Value = "Bearer sample-key", Secret = true });
                    settings.McpServers.Add(server);
                }
                settings.Web.Enabled = true;
                settings.Files.Enabled = true;
                settings.Files.Folders.Add(new FolderGrant { Path = @"C:\Work\Docs", Write = false });
            }
            var protector = new PlainSecretProtector();
            new ChatSettingsStore(paths.SettingsFile, protector).Save(settings);

            var host = DemoChat.Create(Dispatcher.CurrentDispatcher, new PreviewSurface(), root, "Warehouse-2025", protector);
            host.UsePreviewHistory(new SampleHistory(answer));
            return host;
        }

        private static void FillConversation(ChatView view)
        {
            view.OpenChat("sample-open");
            view.PreviewAdd(new ToolRow("list_notes", "in_progress"));
            view.PreviewAdd(MessageFactory.Notice("“Read only” mode: the agent has no write tools."));
            // An already decided card (a collapsed row) and a new one waiting for a decision.
            var decided = new DecisionCard("The agent asks: add a note", new[] { "Text: Call the supplier" },
                new[] { new CardButton("Confirm", "x"), new CardButton("Decline", "y") }, "Warn", approveIndex: 0, subject: "add a note");
            view.PreviewAdd(decided);
            decided.Resolve(0, "Confirm");
            var request = new ConfirmationRequest
            {
                Title = "add a note",
                Lines = new[] { "Text: Check the drawings of sheet 12", "List: Work" },
            };
            _ = view.RequestConfirmationAsync(request, TimeSpan.FromMinutes(5), CancellationToken.None);
            view.PreviewBusy();
            view.PreviewSetInput("");
        }

        // ---- snapshot ----

        private static void Pump()
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            for (var i = 0; i < 4; i++)
            {
                dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                dispatcher.Invoke(() => { }, DispatcherPriority.Background);
            }
        }

        private static void Capture(FrameworkElement content, double width, double height, string file, Window existingWindow = null, Action before = null)
        {
            Window window = existingWindow;
            if (window == null)
            {
                window = new Window
                {
                    Width = width, Height = height, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
                    WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0, Content = content,
                };
                window.Show();
            }
            Pump();
            content.UpdateLayout();
            Pump();
            if (before != null)
            {
                before();
                Pump();
                content.UpdateLayout();
                Pump();
            }

            var w = (int)Math.Ceiling(content.ActualWidth);
            var h = (int)Math.Ceiling(content.ActualHeight);
            if (w == 0 || h == 0)
                throw new InvalidOperationException("Empty window size: " + file);
            var bitmap = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            if (existingWindow != null && existingWindow.Background != null)
            {
                // The window content is transparent: the background is set on the window itself, without it the dark theme would look white in the snapshot.
                var backdrop = new DrawingVisual();
                using (var context = backdrop.RenderOpen())
                    context.DrawRectangle(existingWindow.Background, null, new Rect(0, 0, w, h));
                bitmap.Render(backdrop);
            }
            bitmap.Render(content);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = File.Create(file))
                encoder.Save(stream);

            // The same snapshot into the step log: artifacts from the cloud are not available, and the log can be read programmatically.
            var bytes = File.ReadAllBytes(file);
            var text = Convert.ToBase64String(bytes);
            Console.WriteLine("##PNG-BEGIN " + Path.GetFileName(file) + " " + bytes.Length);
            for (var i = 0; i < text.Length; i += 3000)
                Console.WriteLine("##PNG " + text.Substring(i, Math.Min(3000, text.Length - i)));
            Console.WriteLine("##PNG-END");

            if (existingWindow == null)
            {
                window.Content = null;
                window.Close();
            }
        }
    }

    /// <summary>In-memory history for snapshots: chats with a given modification time (the real store sets the time of saving).</summary>
    internal sealed class SampleHistory : IChatHistory
    {
        private readonly List<ChatSummary> _items;
        private readonly Dictionary<string, ChatRecord> _records = new Dictionary<string, ChatRecord>();

        public SampleHistory(bool includeAnswer = false)
        {
            var now = DateTime.UtcNow;
            _items = new List<ChatSummary>
            {
                Summary("sample-open", "Show my notes and add a reminder", now.AddMinutes(-4), "glm-4.6"),
                Summary("c2", "What time is it now?", now.AddHours(-2), "glm-4.6"),
                Summary("c3", "Compare two notes and suggest which to do first", now.AddDays(-1).AddHours(-1), "kimi-k2"),
                Summary("c4", "Prepare the task list for the week from my notes", now.AddDays(-3), "glm-4.6"),
                Summary("c5", "What to check before sending the drawings", now.AddDays(-12), "qwen3-coder"),
                Summary("c6", "A very long chat title that does not fit into the left column and must be cut off with an ellipsis", now.AddDays(-30), "deepseek-v3.2"),
            };
            _records["sample-open"] = OpenChat();
            _records["sample-answer"] = AnswerChat();
            if (includeAnswer)
                _items.Insert(0, Summary("sample-answer", "What do I have this week and in what order to do it", now.AddMinutes(-1), "glm-4.6"));
        }

        private static ChatSummary Summary(string id, string title, DateTime updated, string model) =>
            new ChatSummary { Id = id, Title = title, UpdatedUtc = updated, Model = model, Messages = 2 };

        private static ChatRecord OpenChat()
        {
            var record = new ChatRecord { Id = "sample-open", Title = "Show my notes and add a reminder", EngineId = EngineIds.BuiltIn, Model = "glm-4.6" };
            record.Items.Add(new TranscriptItem { Kind = TranscriptKind.User, Text = "Show my notes and tell me which of them to do today." });
            record.Items.Add(new TranscriptItem { Kind = TranscriptKind.Thought, Text = "First I will read the list of notes, then find out the current date and time to pick the urgent ones." });
            record.Items.Add(new TranscriptItem { Kind = TranscriptKind.Tool, Text = "demo: list_notes", ToolId = "t1", Status = "completed" });
            record.Items.Add(new TranscriptItem { Kind = TranscriptKind.Tool, Text = "demo: get_time", ToolId = "t2", Status = "completed" });
            record.Items.Add(new TranscriptItem { Kind = TranscriptKind.Tool, Text = "demo: add_note", ToolId = "t3", Status = "failed" });
            record.Items.Add(new TranscriptItem
            {
                Kind = TranscriptKind.Assistant,
                Text = "Found **2 notes**. This is what is worth doing today:\n\n## List\n- \"Call the supplier\" - urgent\n- \"Check the drawings of sheet 12\" - by the end of the day\n\nTo add a reminder, the agent calls a tool:\n```json\n{ \"tool\": \"add_note\", \"text\": \"Check the drawings of sheet 12\" }\n```\nThe tool name `add_note` is visible in the confirmation card. Next you can:\n\n1. Add a reminder with a time.\n2. Export the list together with the dates.\n\nOne note could not be added: writing is off.",
            });
            record.Items.Add(new TranscriptItem { Kind = TranscriptKind.User, Text = "Add a note about the call to the supplier." });
            record.Items.Add(new TranscriptItem { Kind = TranscriptKind.Error, Text = "The model did not answer in 120 s. Check the connection and try again." });
            return record;
        }

        private static ChatRecord AnswerChat()
        {
            var record = new ChatRecord { Id = "sample-answer", Title = "What do I have this week and in what order to do it", EngineId = EngineIds.BuiltIn, Model = "glm-4.6" };
            record.Items.Add(new TranscriptItem { Kind = TranscriptKind.User, Text = "What do I have this week and in what order to do it? Give a table and explain briefly." });
            record.Items.Add(new TranscriptItem { Kind = TranscriptKind.Tool, Text = "demo: list_notes", ToolId = "a1", Status = "completed" });
            record.Items.Add(new TranscriptItem { Kind = TranscriptKind.Tool, Text = "demo: get_time", ToolId = "a2", Status = "completed" });
            record.Items.Add(new TranscriptItem
            {
                Kind = TranscriptKind.Assistant,
                Text = "## Plan for the week\n\nThe notes hold **four** tasks. In order of due date, the urgent one on top:\n\n| Task | Due | Hours | Status |\n|:---|:---:|---:|:---|\n| Call the supplier | today | 0.5 | `urgent` |\n| Check the drawings of sheet 12 | Friday | 3 | in progress |\n| Agree the estimate for the section \"Heating and ventilation\" with the chief project engineer | next week | 6 | waiting for an answer |\n| Update the register of remarks | Friday | 1.5 | not started |\n\nStart with the call: the delivery depends on it, and the rest can be moved.\n\n### How to mark a task as done\n- Tell the agent \"mark as done\" and the name of the task.\n- Or add a new note:\n\n```json\n{ \"tool\": \"add_note\", \"text\": \"Call the supplier\", \"due\": \"2026-12-12\" }\n```\n\n1. The urgent first.\n2. Then what blocks others.\n3. The rest by due date; the tool name `list_notes` will show everything again.",
            });
            return record;
        }

        public IReadOnlyList<ChatSummary> List() => _items;
        public ChatRecord Load(string id) => _records.TryGetValue(id, out var record) ? record : null;
        public void Save(ChatRecord record) { }
        public void Delete(string id) { }
        public void Rename(string id, string title) { }
        public void Clear() { }
    }

    /// <summary>The place to show for snapshots: the window is created by the scenario itself, the host has nothing to open.</summary>
    internal sealed class PreviewSurface : IChatSurface
    {
        public bool IsOpen(string title) => false;
        public void Activate(string title) { }
        public void Open(string title, FrameworkElement view) { }
    }
}
