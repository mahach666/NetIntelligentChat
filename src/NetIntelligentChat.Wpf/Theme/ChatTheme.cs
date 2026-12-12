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
    /// The look of the module's windows: the palette (light and dark) and the element styles from Theme.xaml. One dictionary for the whole module, attached
    /// only to the chat's windows and tabs and not to the application's resources: the host client's styles are not affected.
    /// Colors are in the dictionary under keys (Bg, Text, Accent…), styles refer to them through DynamicResource, so a theme change
    /// is applied to all open windows at once.
    /// </summary>
    internal static class ChatTheme
    {
        private const string ResourceName = "NetIntelligentChat.Theme.xaml";

        private static readonly object Gate = new object();
        private static ResourceDictionary _resources;
        private static string _mode = ThemeModes.Auto;

        /// <summary>
        /// The host application's own theme for the "auto" mode: true dark, false light, null unknown (then the Windows theme is used).
        /// Set by the host (ChatHostBuilder.HostTheme), for example Pilot reports its theme through IPilotDialogService.
        /// </summary>
        public static Func<bool?> HostPrefersDark { get; set; }

        /// <summary>The theme changed (the user chose another one or the application's theme changed in the "auto" mode).</summary>
        public static event EventHandler Changed;

        public static bool IsDark { get; private set; }

        public static string Mode => _mode;

        /// <summary>The dictionary with the palette and styles. Created on first access, on the UI thread.</summary>
        public static ResourceDictionary Resources
        {
            get
            {
                EnsureCreated();
                return _resources;
            }
        }

        /// <summary>Applies a mode: "auto" takes the host application's theme (or the Windows theme if it is unknown), "light" and "dark" set it explicitly.</summary>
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

        /// <summary>The mode the header button will switch on: light and dark in turn, relative to what the user sees.</summary>
        public static string NextMode() => IsDark ? ThemeModes.Light : ThemeModes.Dark;

        public static Style Style(string key) => (Style)Resources[key];

        /// <summary>A dictionary for windows, tooltips and menus: they have their own trees, the chat's resources do not get there by themselves.</summary>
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
                        throw new InvalidOperationException("The assembly has no resource " + ResourceName);
                    // Styles refer to the palette brushes, so the palette must be put in before the styles are parsed.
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

        /// <summary>The theme for the "auto" mode: first the host's theme, otherwise Windows. A failure of the request to the host must not break the window.</summary>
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
                // The host did not answer (the service is not ready yet, the object is destroyed): the Windows theme stays.
            }
            return WindowsPrefersDark();
        }

        /// <summary>The Windows apps theme: 0 in AppsUseLightTheme means dark. If the value is missing, the theme counts as light.</summary>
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

        // ---- palettes ----
        // Neutral grays with a slight cool tint (like the Pilot interface) and one accent color: it is needed only for an action, focus and the selected item.
        // There is no pure white or black: the window background is slightly thinner than "paper", the input box and popups are a step lighter.
        // The text contrast is verified: Text, Muted and Faint are not below 4.5:1 on all backgrounds of both themes (Faint used to give 2.6:1 on light and 3.4:1 on dark).
        // The transparent "soft" variants (#AARRGGBB) are needed for backgrounds: warning, error, selected.

        /// <summary>The palettes for the contrast check in interface snapshots (UiPreview).</summary>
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
