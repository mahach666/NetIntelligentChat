using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.History;
using NetIntelligentChat.Core.Settings;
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
            Ui.Animations = false; // кадр не должен прийтись на середину появления или мигания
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
            failures += Run("palette-contrast", PaletteContrast);
            foreach (var theme in new[] { ThemeModes.Light, ThemeModes.Dark })
                failures += Run(theme + "-answer", () => Scenarios.Answer(work, theme, output));
            failures += Run("light-narrow-welcome", () => Scenarios.NarrowWelcome(work, ThemeModes.Light, output));
            failures += Run("dark-narrow-overlay", () => Scenarios.NarrowOverlay(work, ThemeModes.Dark, output));
            failures += Run("light-focus-ring", () => Scenarios.FocusRing(work, ThemeModes.Light, output));
            failures += Run("light-narrow", () => Scenarios.Narrow(work, ThemeModes.Light, output));
            failures += Run("dark-narrow", () => Scenarios.Narrow(work, ThemeModes.Dark, output));
            failures += Run("light-setup", () => Scenarios.Setup(work, ThemeModes.Light, output));
            failures += Run("dark-settings-access", () => Scenarios.Settings(work, ThemeModes.Dark, output, "access"));
            failures += Run("light-settings-general", () => Scenarios.Settings(work, ThemeModes.Light, output, "general"));
            foreach (var theme in new[] { ThemeModes.Light, ThemeModes.Dark })
            {
                failures += Run(theme + "-modes", () => Scenarios.Modes(work, theme, output, "ru"));
                failures += Run(theme + "-effort", () => Scenarios.Effort(work, theme, output, "ru"));
            }
            // Английский интерфейс: снимки и проверка, что в нём не осталось русского текста (кроме данных образца).
            failures += Run("en-light-welcome", () => Scenarios.EnglishWelcome(work, ThemeModes.Light, output));
            failures += Run("en-dark-modes", () => Scenarios.Modes(work, ThemeModes.Dark, output, "en"));
            failures += Run("en-light-effort", () => Scenarios.Effort(work, ThemeModes.Light, output, "en"));
            failures += Run("en-light-settings", () => Scenarios.EnglishSettings(work, ThemeModes.Light, output));
            failures += Run("en-light-connections", () => Scenarios.Connections(work, ThemeModes.Light, output, "en"));
            failures += Run("en-dark-connections", () => Scenarios.Connections(work, ThemeModes.Dark, output, "en"));
            failures += Run("dark-connections", () => Scenarios.Connections(work, ThemeModes.Dark, output, "ru"));
            failures += Run("en-dark-chat", () => Scenarios.EnglishChat(work, ThemeModes.Dark, output));
            failures += Run("language-switch", () => Scenarios.LanguageSwitch(work, output));

            app.Shutdown();
            Console.WriteLine(failures == 0 ? "UI-PREVIEW OK" : "UI-PREVIEW FAILED: " + failures);
            return failures == 0 ? 0 : 1;
        }

        /// <summary>Режим «авто» повторяет тему хозяина, а при отсутствии или сбое ответа берёт тему Windows.</summary>
        private static void ThemeAutoFollowsHost()
        {
            var previous = ChatTheme.HostPrefersDark;
            try
            {
                ChatTheme.HostPrefersDark = () => true;
                ChatTheme.Apply(ThemeModes.Auto);
                if (!ChatTheme.IsDark) throw new InvalidOperationException("Хозяин сообщил тёмную тему, а чат светлый.");
                ChatTheme.HostPrefersDark = () => false;
                ChatTheme.Apply(ThemeModes.Auto);
                if (ChatTheme.IsDark) throw new InvalidOperationException("Хозяин сообщил светлую тему, а чат тёмный.");
                ChatTheme.HostPrefersDark = () => throw new InvalidOperationException("хозяин не ответил");
                ChatTheme.Apply(ThemeModes.Auto);
                if (ChatTheme.IsDark != ChatTheme.WindowsPrefersDark()) throw new InvalidOperationException("При сбое хозяина чат должен взять тему Windows.");
                ChatTheme.HostPrefersDark = () => null;
                ChatTheme.Apply(ThemeModes.Auto);
                if (ChatTheme.IsDark != ChatTheme.WindowsPrefersDark()) throw new InvalidOperationException("Без ответа хозяина чат должен взять тему Windows.");
            }
            finally
            {
                ChatTheme.HostPrefersDark = previous;
            }
        }

        /// <summary>
        /// Цвет текста и цвет акцента читаются на любой подложке палитры: отношение яркостей по WCAG не ниже 4.5:1 (обычный текст, уровень AA).
        /// Раньше «Faint» давал 2.6:1 на светлой и 3.4:1 на тёмной теме; теперь шаг падает, если такое вернётся.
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
                            problems.Add(entry.Key + ": " + text + " на " + surface + " " + ratio.ToString("0.00"));
                    }
                }
                // Текст на заливке: надпись на кнопке акцента; предупреждение и ошибка на своих полупрозрачных подложках поверх фона.
                var onAccent = Contrast(palette["AccentText"], palette["Accent"]);
                if (onAccent < 4.5)
                    problems.Add(entry.Key + ": AccentText на Accent " + onAccent.ToString("0.00"));
                foreach (var pair in new[] { new[] { "Warn", "WarnSoft" }, new[] { "Danger", "DangerSoft" }, new[] { "Text", "WarnSoft" } })
                {
                    var soft = Blend(palette[pair[1]], palette["Bg"]);
                    var ratio = Contrast(palette[pair[0]], soft);
                    if (ratio < 4.5)
                        problems.Add(entry.Key + ": " + pair[0] + " на " + pair[1] + " " + ratio.ToString("0.00"));
                }
            }
            if (problems.Count > 0)
                throw new InvalidOperationException("Контраст ниже 4.5:1: " + string.Join("; ", problems));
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
        public static void Welcome(string work, string theme, string output)
        {
            var host = CreateHost(work, theme, configured: true);
            var view = new ChatView(host);
            Capture(view, 1280, 820, Path.Combine(output, theme + "-welcome.png"));
        }

        /// <summary>Первый запуск: провайдер не настроен, на пустом экране предложение открыть настройки.</summary>
        public static void Setup(string work, string theme, string output)
        {
            var host = CreateHost(work, theme, configured: false);
            var view = new ChatView(host);
            Capture(view, 1280, 820, Path.Combine(output, theme + "-setup.png"));
        }

        /// <summary>Длинный ответ с заголовком, списками, кодом и таблицей, прокрученный к началу: как выглядит сам текст, а не хвост беседы.</summary>
        public static void Answer(string work, string theme, string output)
        {
            var host = CreateHost(work, theme, configured: true, answer: true);
            var view = new ChatView(host);
            view.OpenChat("sample-answer");
            view.PreviewSetInput("");
            view.PreviewRefreshList();
            Capture(view, 1280, 900, Path.Combine(output, theme + "-answer.png"), before: () => view.PreviewScrollTop());
        }

        public static void Narrow(string work, string theme, string output)
        {
            var host = CreateHost(work, theme, configured: true);
            var view = new ChatView(host);
            FillConversation(view);
            Capture(view, 860, 760, Path.Combine(output, theme + "-narrow.png"), before: () =>
            {
                if (view.PreviewSidebarMode() != "docked")
                    throw new InvalidOperationException("В окне 860 px список чатов должен стоять слева, а он: " + view.PreviewSidebarMode());
            });
        }

        /// <summary>Узкое окно (вкладка Pilot в обычном, не развёрнутом окне): список чатов скрыт, пустой экран не обрезан.</summary>
        public static void NarrowWelcome(string work, string theme, string output)
        {
            var host = CreateHost(work, theme, configured: true);
            var view = new ChatView(host);
            Capture(view, 520, 640, Path.Combine(output, theme + "-narrow-welcome.png"), before: () =>
            {
                if (view.PreviewSidebarMode() != "hidden")
                    throw new InvalidOperationException("В окне 520 px список чатов должен быть скрыт, а он: " + view.PreviewSidebarMode());
                if (!view.PreviewWelcomeFits())
                    throw new InvalidOperationException("Пустой экран шире видимой области беседы: его края обрезаются.");
            });
        }

        /// <summary>Узкое окно, список чатов открыт кнопкой: он лежит поверх беседы и не сжимает её.</summary>
        public static void NarrowOverlay(string work, string theme, string output)
        {
            var host = CreateHost(work, theme, configured: true);
            var view = new ChatView(host);
            FillConversation(view);
            view.PreviewRefreshList();
            Capture(view, 520, 640, Path.Combine(output, theme + "-narrow-overlay.png"), before: () =>
            {
                view.PreviewToggleSidebar();
                if (view.PreviewSidebarMode() != "overlay")
                    throw new InvalidOperationException("Список чатов в узком окне должен открываться поверх беседы, а он: " + view.PreviewSidebarMode());
            });
        }

        /// <summary>Кнопка режима с клавиатурным фокусом (заливка). Кольцо вокруг неё WPF рисует только при вводе с клавиатуры, на снимке его может не быть: настоящая проверка Tab идёт в клиенте.</summary>
        public static void FocusRing(string work, string theme, string output)
        {
            var host = CreateHost(work, theme, configured: true);
            var view = new ChatView(host);
            Capture(view, 1000, 700, Path.Combine(output, theme + "-focus-ring.png"), before: () =>
                Console.WriteLine("focus-ring: фокус на кнопке режима получен = " + view.PreviewFocusModeChip()));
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
            var host = CreateHost(work, theme, configured: true);
            var view = new ChatView(host);
            var panel = view.PreviewModelPicker();
            var holder = new Border { Padding = new Thickness(30), Width = 520 };
            holder.SetResourceReference(Border.BackgroundProperty, "Bg");
            ChatTheme.Attach(holder);
            holder.Child = panel;
            Capture(holder, 520, 600, Path.Combine(output, theme + "-picker.png"));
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

        /// <summary>Список «Режим» под полем ввода: три режима с описаниями, галочка у выбранного.</summary>
        public static void Modes(string work, string theme, string output, string language)
        {
            var host = CreateHost(work, theme, configured: true, language: language, unattended: true);
            var view = new ChatView(host);
            host.Mode.Set(AccessLevel.Ask);
            var panel = view.PreviewModeMenu();
            var holder = Holder(panel, 520);
            Capture(holder, 520, 470, Path.Combine(output, Prefix(language) + theme + "-modes.png"));
            if (language == "en")
                AssertNoRussian("modes", holder);
        }

        /// <summary>Список усилия рассуждения (effort) для модели, у которой такой параметр есть.</summary>
        public static void Effort(string work, string theme, string output, string language)
        {
            var host = CreateHost(work, theme, configured: true, language: language, effortModel: true);
            var view = new ChatView(host);
            var panel = view.PreviewEffortMenu();
            var holder = Holder(panel, 480);
            Capture(holder, 480, 500, Path.Combine(output, Prefix(language) + theme + "-effort.png"));
            if (language == "en")
                AssertNoRussian("effort", holder);
        }

        /// <summary>Вся оболочка чата с рядом кнопок под полем ввода (модель, рассуждение, режим, доступ) на русском: для сравнения с английским.</summary>
        public static void EnglishWelcome(string work, string theme, string output)
        {
            var host = CreateHost(work, theme, configured: true, language: "en", unattended: true, effortModel: true);
            var view = new ChatView(host);
            Capture(view, 1280, 820, Path.Combine(output, "en-" + theme + "-welcome.png"));
            AssertNoRussian("welcome", view);
        }

        public static void EnglishChat(string work, string theme, string output)
        {
            var host = CreateHost(work, theme, configured: true, language: "en");
            var view = new ChatView(host);
            FillConversation(view);
            view.PreviewRefreshList();
            Capture(view, 1280, 900, Path.Combine(output, "en-" + theme + "-chat.png"));
        }

        /// <summary>
        /// Подключения без ключа API: на вкладке модели OpenRouter кнопка «Sign in with OpenRouter», на вкладке «Внешний движок» страница агента командной строки
        /// (Gemini): найден ли он, как установить и войти, условия провайдера, кнопки проверки и входа.
        /// </summary>
        public static void Connections(string work, string theme, string output, string language)
        {
            var host = CreateHost(work, theme, configured: true, language: language, effortModel: true, engine: "gemini");
            var window = new SettingsWindow(host) { Width = 780, Height = 900, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0 };
            window.ShowTab("model");
            window.Show();
            Pump();
            var content = (FrameworkElement)window.Content;
            Capture(content, window.ActualWidth, window.ActualHeight, Path.Combine(output, Prefix(language) + theme + "-settings-signin.png"), existingWindow: window);
            if (language == "en")
                AssertNoRussian("settings-signin", content);
            window.ShowTab("external");
            Pump();
            Capture(content, window.ActualWidth, window.ActualHeight, Path.Combine(output, Prefix(language) + theme + "-settings-cli.png"), existingWindow: window);
            if (language == "en")
                AssertNoRussian("settings-cli", content);
            window.Close();
        }

        public static void EnglishSettings(string work, string theme, string output)
        {
            var host = CreateHost(work, theme, configured: true, language: "en", unattended: true);
            var window = new SettingsWindow(host) { Width = 780, Height = 760, WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = 0 };
            window.ShowTab("general");
            window.Show();
            Pump();
            var content = (FrameworkElement)window.Content;
            Capture(content, window.ActualWidth, window.ActualHeight, Path.Combine(output, "en-" + theme + "-settings-general.png"), existingWindow: window);
            AssertNoRussian("settings", content);
            window.ShowTab("model");
            Pump();
            Capture(content, window.ActualWidth, window.ActualHeight, Path.Combine(output, "en-" + theme + "-settings-model.png"), existingWindow: window);
            window.Close();
        }

        /// <summary>Смена языка в работающем чате: оболочка пересобирается, набранный текст и беседа остаются, русский возвращается так же.</summary>
        public static void LanguageSwitch(string work, string output)
        {
            var host = CreateHost(work, ThemeModes.Light, configured: true, language: "ru");
            var view = new ChatView(host);
            view.OpenChat("sample-open");
            view.PreviewSetInput("черновик сообщения");
            var items = view.PreviewTranscriptCount;
            Pump();
            Require(!Untranslated.Find(view, new HashSet<string>()).All(line => !line.Contains("Settings")), "до смены язык должен быть русским");

            var english = host.Settings.Clone();
            english.Language = "en";
            host.ApplySettings(english);
            Pump();
            Require(view.PreviewInput == "черновик сообщения", "набранный текст потерян при смене языка: «" + view.PreviewInput + "»");
            Require(view.PreviewTranscriptCount >= items, "беседа потеряла сообщения при смене языка");
            var chrome = Untranslated.Find(view, SampleData.Concat(new[] { "черновик сообщения" }).ToHashSet());
            var remaining = chrome.Where(line => !IsConversationData(line)).ToList();
            Require(remaining.Count == 0, "после смены языка остался русский текст:\n" + string.Join("\n", remaining));

            var russian = host.Settings.Clone();
            russian.Language = "ru";
            host.ApplySettings(russian);
            Pump();
            Require(view.PreviewInput == "черновик сообщения", "набранный текст потерян при возврате на русский");
            Require(Untranslated.Find(view, new HashSet<string>()).Any(line => line.Contains("Settings")), "после возврата интерфейс остался английским");
        }

        private static void Require(bool condition, string message)
        {
            if (!condition)
                throw new InvalidOperationException(message);
        }

        private static string Prefix(string language) => language == "en" ? "en-" : "";

        private static Border Holder(FrameworkElement panel, double width)
        {
            var holder = new Border { Padding = new Thickness(30), Width = width };
            holder.SetResourceReference(Border.BackgroundProperty, "Bg");
            ChatTheme.Attach(holder);
            holder.Child = panel;
            return holder;
        }

        /// <summary>Данные образца (названия чатов, проект, имя провайдера): они русские в любом языке интерфейса.</summary>
        private static readonly HashSet<string> SampleData = new HashSet<string>
        {
            "Склад-2025", "Локальная модель", "Чат с ИИ" /* название вкладки: по нему вкладку находят, не переводится */, "Русский" /* название языка пишется на нём самом */, "Покажи мои заметки и добавь напоминание", "Который сейчас час?",
            "Сравни две заметки и предложи, какую сделать первой", "Подготовь список задач на неделю по моим заметкам",
            "Что нужно проверить перед отправкой чертежей", "Очень длинное название чата", "Что у меня на этой неделе",
        };

        /// <summary>Строки беседы образца (сообщения пользователя и ответы): это содержимое чата, а не оболочка.</summary>
        private static bool IsConversationData(string line) => line.StartsWith("ChatView/AdornerDecorator/Grid/Grid/ScrollViewer/");

        private static void AssertNoRussian(string name, DependencyObject root)
        {
            var found = Untranslated.Find(root, SampleData);
            if (found.Count > 0)
                throw new InvalidOperationException("Русский текст в английском интерфейсе (" + name + "):\n" + string.Join("\n", found));
        }

        // ---- данные ----

        private static ChatHost CreateHost(string work, string theme, bool configured, bool answer = false, string language = "ru", bool unattended = false, bool effortModel = false, string engine = null)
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
                settings.Providers.Add(new BuiltInAgentSettings { Id = "local", Name = "Локальная модель", BaseUrl = "http://127.0.0.1:11434/v1" });
                settings.ActiveProviderId = "go";
                settings.ModelId = "glm-4.6";
                if (effortModel)
                {
                    settings.ActiveProviderId = "router";
                    settings.ModelId = "openai/gpt-5";
                    settings.SetEffort("router", "openai/gpt-5", "high");
                }
                settings.Web.Enabled = true;
                settings.Files.Enabled = true;
                settings.Files.Folders.Add(new FolderGrant { Path = @"C:\Work\Docs", Write = false });
            }
            var protector = new PlainSecretProtector();
            new ChatSettingsStore(paths.SettingsFile, protector).Save(settings);

            var host = DemoChat.Create(Dispatcher.CurrentDispatcher, new PreviewSurface(), root, "Склад-2025", protector);
            host.UsePreviewHistory(new SampleHistory(answer));
            return host;
        }

        private static void FillConversation(ChatView view)
        {
            view.OpenChat("sample-open");
            view.PreviewAdd(new ToolRow("list_notes", "in_progress"));
            view.PreviewAdd(MessageFactory.Notice("“Read only” mode: the agent has no write tools."));
            // Уже решённая карточка (свёрнутая строка) и новая, ждущая решения.
            var decided = new DecisionCard("Агент просит: добавить заметку", new[] { "Текст: Позвонить поставщику" },
                new[] { new CardButton("Confirm", "x"), new CardButton("Decline", "y") }, "Warn", approveIndex: 0, subject: "добавить заметку");
            view.PreviewAdd(decided);
            decided.Resolve(0, "Confirm");
            var request = new ConfirmationRequest
            {
                Title = "добавить заметку",
                Lines = new[] { "Текст: Проверить чертежи листа 12", "Список: Рабочие" },
            };
            _ = view.RequestConfirmationAsync(request, TimeSpan.FromMinutes(5), CancellationToken.None);
            view.PreviewBusy();
            view.PreviewSetInput("");
        }

        // ---- снимок ----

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
                throw new InvalidOperationException("Пустой размер окна: " + file);
            var bitmap = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            if (existingWindow != null && existingWindow.Background != null)
            {
                // Содержимое окна прозрачно: фон задан самому окну, без него тёмная тема на снимке выглядела бы на белом.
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

            // Тот же снимок в журнал шага: артефакты из облака недоступны, а журнал читается программно.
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

    /// <summary>История из памяти для снимков: чаты с заданным временем изменения (настоящее хранилище ставит время сохранения).</summary>
    internal sealed class SampleHistory : IChatHistory
    {
        private readonly List<ChatSummary> _items;
        private readonly Dictionary<string, ChatRecord> _records = new Dictionary<string, ChatRecord>();

        public SampleHistory(bool includeAnswer = false)
        {
            var now = DateTime.UtcNow;
            _items = new List<ChatSummary>
            {
                Summary("sample-open", "Покажи мои заметки и добавь напоминание", now.AddMinutes(-4), "glm-4.6"),
                Summary("c2", "Который сейчас час?", now.AddHours(-2), "glm-4.6"),
                Summary("c3", "Сравни две заметки и предложи, какую сделать первой", now.AddDays(-1).AddHours(-1), "kimi-k2"),
                Summary("c4", "Подготовь список задач на неделю по моим заметкам", now.AddDays(-3), "glm-4.6"),
                Summary("c5", "Что нужно проверить перед отправкой чертежей", now.AddDays(-12), "qwen3-coder"),
                Summary("c6", "Очень длинное название чата, которое не помещается в левую колонку и должно обрезаться многоточием", now.AddDays(-30), "deepseek-v3.2"),
            };
            _records["sample-open"] = OpenChat();
            _records["sample-answer"] = AnswerChat();
            if (includeAnswer)
                _items.Insert(0, Summary("sample-answer", "Что у меня на этой неделе и в каком порядке делать", now.AddMinutes(-1), "glm-4.6"));
        }

        private static ChatSummary Summary(string id, string title, DateTime updated, string model) =>
            new ChatSummary { Id = id, Title = title, UpdatedUtc = updated, Model = model, Messages = 2 };

        private static ChatRecord OpenChat()
        {
            var record = new ChatRecord { Id = "sample-open", Title = "Покажи мои заметки и добавь напоминание", EngineId = EngineIds.BuiltIn, Model = "glm-4.6" };
            record.Items.Add(new TranscriptItem { Kind = TranscriptKind.User, Text = "Покажи мои заметки и скажи, что из них сделать сегодня." });
            record.Items.Add(new TranscriptItem { Kind = TranscriptKind.Thought, Text = "Сначала прочитаю список заметок, затем узнаю текущую дату и время, чтобы выбрать срочные дела." });
            record.Items.Add(new TranscriptItem { Kind = TranscriptKind.Tool, Text = "demo: list_notes", ToolId = "t1", Status = "completed" });
            record.Items.Add(new TranscriptItem { Kind = TranscriptKind.Tool, Text = "demo: get_time", ToolId = "t2", Status = "completed" });
            record.Items.Add(new TranscriptItem { Kind = TranscriptKind.Tool, Text = "demo: add_note", ToolId = "t3", Status = "failed" });
            record.Items.Add(new TranscriptItem
            {
                Kind = TranscriptKind.Assistant,
                Text = "Нашёл **2 заметки**. Вот что стоит сделать сегодня:\n\n## Список\n- «Позвонить поставщику» — срочно\n- «Проверить чертежи листа 12» — до конца дня\n\nЧтобы добавить напоминание, агент вызывает инструмент:\n```json\n{ \"tool\": \"add_note\", \"text\": \"Проверить чертежи листа 12\" }\n```\nИмя инструмента `add_note` видно в карточке подтверждения. Дальше можно:\n\n1. Добавить напоминание с временем.\n2. Выгрузить список вместе с датами.\n\nОдну заметку добавить не удалось: запись выключена.",
            });
            record.Items.Add(new TranscriptItem { Kind = TranscriptKind.User, Text = "Добавь заметку про звонок поставщику." });
            record.Items.Add(new TranscriptItem { Kind = TranscriptKind.Error, Text = "Модель не ответила за 120 с. Проверьте подключение и попробуйте ещё раз." });
            return record;
        }

        private static ChatRecord AnswerChat()
        {
            var record = new ChatRecord { Id = "sample-answer", Title = "Что у меня на этой неделе и в каком порядке делать", EngineId = EngineIds.BuiltIn, Model = "glm-4.6" };
            record.Items.Add(new TranscriptItem { Kind = TranscriptKind.User, Text = "Что у меня на этой неделе и в каком порядке делать? Дай таблицей и коротко объясни." });
            record.Items.Add(new TranscriptItem { Kind = TranscriptKind.Tool, Text = "demo: list_notes", ToolId = "a1", Status = "completed" });
            record.Items.Add(new TranscriptItem { Kind = TranscriptKind.Tool, Text = "demo: get_time", ToolId = "a2", Status = "completed" });
            record.Items.Add(new TranscriptItem
            {
                Kind = TranscriptKind.Assistant,
                Text = "## План на неделю\n\nВ заметках **четыре** дела. Порядок по срокам, срочное сверху:\n\n| Дело | Срок | Часов | Статус |\n|:---|:---:|---:|:---|\n| Позвонить поставщику | сегодня | 0.5 | `срочно` |\n| Проверить чертежи листа 12 | пятница | 3 | в работе |\n| Согласовать смету по разделу «Отопление и вентиляция» с главным инженером проекта | следующая неделя | 6 | ждёт ответа |\n| Обновить реестр замечаний | пятница | 1.5 | не начато |\n\nНачните со звонка: от него зависит поставка, а остальное можно двигать.\n\n### Как отметить сделанное\n- Скажите агенту «отметь сделанным» и название дела.\n- Или добавьте новую заметку:\n\n```json\n{ \"tool\": \"add_note\", \"text\": \"Позвонить поставщику\", \"due\": \"2026-12-12\" }\n```\n\n1. Сначала срочное.\n2. Потом то, что блокирует других.\n3. Остальное по сроку; имя инструмента `list_notes` покажет всё ещё раз.",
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

    /// <summary>Место показа для снимков: окно создаёт сам сценарий, хозяину открывать нечего.</summary>
    internal sealed class PreviewSurface : IChatSurface
    {
        public bool IsOpen(string title) => false;
        public void Activate(string title) { }
        public void Open(string title, FrameworkElement view) { }
    }
}
