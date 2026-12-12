using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using Microsoft.Win32;
using NetIntelligentChat.Core.Settings;

namespace NetIntelligentChat.Wpf
{
    /// <summary>
    /// Оформление окон модуля: палитра (светлая и тёмная) и стили элементов из Theme.xaml. Словарь один на весь модуль и подключается
    /// только к окнам и вкладкам чата, а не к ресурсам приложения: стили клиента Pilot не затрагиваются.
    /// Цвета лежат в словаре под ключами (Bg, Text, Accent…), стили ссылаются на них через DynamicResource, поэтому смена темы
    /// применяется ко всем открытым окнам сразу.
    /// </summary>
    internal static class ChatTheme
    {
        private const string ResourceName = "NetIntelligentChat.Theme.xaml";

        private static readonly object Gate = new object();
        private static ResourceDictionary _resources;
        private static string _mode = ThemeModes.Auto;

        /// <summary>
        /// Тема самого приложения-хозяина для режима «авто»: true тёмная, false светлая, null неизвестна (тогда берётся тема Windows).
        /// Задаётся хозяином (ChatHostBuilder.HostTheme), например Pilot сообщает свою тему через IPilotDialogService.
        /// </summary>
        public static Func<bool?> HostPrefersDark { get; set; }

        /// <summary>Тема сменилась (пользователь выбрал другую или изменилась тема приложения при режиме «авто»).</summary>
        public static event EventHandler Changed;

        public static bool IsDark { get; private set; }

        public static string Mode => _mode;

        /// <summary>Словарь с палитрой и стилями. Создаётся при первом обращении, в UI-потоке.</summary>
        public static ResourceDictionary Resources
        {
            get
            {
                EnsureCreated();
                return _resources;
            }
        }

        /// <summary>Применяет режим: «auto» берёт тему приложения-хозяина (а если она неизвестна, тему Windows), «light» и «dark» задают её явно.</summary>
        public static void Apply(string mode)
        {
            EnsureCreated();
            _mode = ThemeModes.Normalize(mode);
            var dark = _mode == ThemeModes.Dark || (_mode == ThemeModes.Auto && AutoPrefersDark());
            lock (Gate)
            {
                var changed = dark != IsDark || !_paletteApplied;
                IsDark = dark;
                if (changed)
                    ApplyPalette(dark ? Dark : Light);
                _paletteApplied = true;
                if (changed)
                    Changed?.Invoke(null, EventArgs.Empty);
            }
        }

        /// <summary>Режим, который включит кнопка в шапке: светлая и тёмная по очереди относительно того, что видит пользователь.</summary>
        public static string NextMode() => IsDark ? ThemeModes.Light : ThemeModes.Dark;

        public static Style Style(string key) => (Style)Resources[key];

        /// <summary>Словарь для окон, всплывающих подсказок и меню: у них свои деревья, ресурсы чата туда сами не попадают.</summary>
        public static void Attach(FrameworkElement element)
        {
            if (!element.Resources.MergedDictionaries.Contains(Resources))
                element.Resources.MergedDictionaries.Add(Resources);
        }

        private static bool _paletteApplied;

        private static void EnsureCreated()
        {
            lock (Gate)
            {
                if (_resources != null)
                    return;
                var dictionary = new ResourceDictionary();
                using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName))
                {
                    if (stream == null)
                        throw new InvalidOperationException("В сборке нет ресурса " + ResourceName);
                    // Стили ссылаются на кисти палитры, поэтому палитру нужно положить до разбора стилей.
                    var light = Light;
                    foreach (var pair in light)
                        dictionary[pair.Key] = Brush(pair.Value);
                    var styles = (ResourceDictionary)XamlReader.Load(stream);
                    dictionary.MergedDictionaries.Add(styles);
                }
                _resources = dictionary;
                IsDark = false;
            }
        }

        private static void ApplyPalette(Dictionary<string, string> palette)
        {
            foreach (var pair in palette)
                _resources[pair.Key] = Brush(pair.Value);
        }

        private static SolidColorBrush Brush(string text)
        {
            var color = (Color)ColorConverter.ConvertFromString(text);
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        /// <summary>Тема для режима «авто»: сначала тема хозяина, иначе Windows. Сбой запроса к хозяину не должен ломать окно.</summary>
        internal static bool AutoPrefersDark()
        {
            try
            {
                var host = HostPrefersDark?.Invoke();
                if (host.HasValue)
                    return host.Value;
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                // Хозяин не ответил (служба ещё не готова, объект уничтожен): остаётся тема Windows.
            }
            return WindowsPrefersDark();
        }

        /// <summary>Тема приложений Windows: 0 в AppsUseLightTheme значит тёмную. Если параметра нет, считаем тему светлой.</summary>
        internal static bool WindowsPrefersDark()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    var value = key?.GetValue("AppsUseLightTheme");
                    return value is int number && number == 0;
                }
            }
            catch (Exception ex) when (ex is System.Security.SecurityException || ex is UnauthorizedAccessException || ex is IOException)
            {
                return false;
            }
        }

        // ---- палитры ----
        // Нейтральные серые с лёгким холодным оттенком (как у интерфейса Pilot) и один цвет акцента: он нужен только для действия, фокуса и выбранного.
        // Чистых белого и чёрного нет: фон окна чуть тоньше «бумаги», поле ввода и всплывающие окна на ступень светлее.
        // Контраст текста проверен: Text, Muted и Faint не ниже 4.5:1 на всех подложках обеих тем (Faint раньше давал 2.6:1 на светлой и 3.4:1 на тёмной).
        // Прозрачные «мягкие» варианты (#AARRGGBB) нужны для подложек: предупреждение, ошибка, выбранное.

        /// <summary>Палитры для проверки контраста в снимках интерфейса (UiPreview).</summary>
        internal static IReadOnlyDictionary<string, string> LightPalette => Light;

        internal static IReadOnlyDictionary<string, string> DarkPalette => Dark;

        private static Dictionary<string, string> Light => new Dictionary<string, string>
        {
            ["Bg"] = "#FBFBFC",
            ["Surface"] = "#F3F4F6",
            ["Raised"] = "#FFFFFF",
            ["Bubble"] = "#ECEEF2",
            ["Hover"] = "#EBEDF1",
            ["Active"] = "#E0E3E9",
            ["Border"] = "#E2E5EA",
            ["BorderStrong"] = "#C9CED7",
            ["Text"] = "#14171C",
            ["Muted"] = "#4F5867",
            ["Faint"] = "#5F6A7C",
            ["Accent"] = "#2160E0",
            ["AccentHover"] = "#1A4FC4",
            ["AccentText"] = "#FFFFFF",
            ["AccentSoft"] = "#1F2160E0",
            ["Danger"] = "#C62A1F",
            ["DangerSoft"] = "#1AD92D20",
            ["Warn"] = "#9A4A07",
            ["WarnSoft"] = "#24F59E0B",
            ["Success"] = "#13703A",
            ["SuccessSoft"] = "#1A16A34A",
            ["CodeBg"] = "#F2F3F6",
            ["ScrollThumb"] = "#C7CCD4",
            ["ScrollThumbHover"] = "#A5ACB8",
        };

        private static Dictionary<string, string> Dark => new Dictionary<string, string>
        {
            ["Bg"] = "#101114",
            ["Surface"] = "#15171B",
            ["Raised"] = "#1B1D22",
            ["Bubble"] = "#23262C",
            ["Hover"] = "#22252B",
            ["Active"] = "#2C3037",
            ["Border"] = "#262930",
            ["BorderStrong"] = "#383C45",
            ["Text"] = "#E8EAED",
            ["Muted"] = "#A0A7B2",
            ["Faint"] = "#8B93A0",
            ["Accent"] = "#6BA5FF",
            ["AccentHover"] = "#8ABAFF",
            ["AccentText"] = "#07101F",
            ["AccentSoft"] = "#296BA5FF",
            ["Danger"] = "#F47A80",
            ["DangerSoft"] = "#24F2666C",
            ["Warn"] = "#F0B45A",
            ["WarnSoft"] = "#29F0B45A",
            ["Success"] = "#4CC38A",
            ["SuccessSoft"] = "#244CC38A",
            ["CodeBg"] = "#131519",
            ["ScrollThumb"] = "#3A3E46",
            ["ScrollThumbHover"] = "#565B66",
        };
    }
}
