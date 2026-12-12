using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;

namespace NetIntelligentChat.Core.Localization
{
    /// <summary>
    /// Interface texts in the selected language. The key is the English text exactly as written in the code: <c>Loc.T("New chat")</c>.
    /// For English the text is returned as is; for another language its translation from the built-in table (see <c>Translations</c>) is returned.
    /// A text without a translation is shown in English, never empty. A host adds translations of its own texts with <see cref="Register"/>,
    /// including the texts it passes into the profile (<c>ChatBranding</c>, tool groups, suggestions).
    /// There is one language per process: the chat lives inside one application, and every window and tab reads the language from here.
    /// </summary>
    public static class Loc
    {
        private static readonly object Gate = new object();
        private static readonly Dictionary<string, Dictionary<string, string>> Builtin = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        private static readonly Dictionary<string, Dictionary<string, string>> Host = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        private static Dictionary<string, string> _current;
        private static string _language = LanguageCodes.English;

        /// <summary>Code of the current language, for example <c>en</c> or <c>ru</c>.</summary>
        public static string Language => Volatile.Read(ref _language);

        /// <summary>The language changed (after <see cref="Use"/> with another language). Windows rebuild their captions.</summary>
        public static event EventHandler Changed;

        /// <summary>Selects the interface language. An unknown code or <c>auto</c> gives English.</summary>
        public static void Use(string language)
        {
            var code = LanguageCodes.Normalize(language);
            if (code == LanguageCodes.Auto)
                code = LanguageCodes.English;
            bool changed;
            lock (Gate)
            {
                changed = code != _language;
                _language = code;
                _current = Merged(code);
            }
            if (changed)
                Changed?.Invoke(null, EventArgs.Empty);
        }

        /// <summary>
        /// Adds the host's translations. The key is the English text as written in the host's code, the value is its translation; equal keys
        /// overwrite the built-in ones. May be called before or after <see cref="Use"/>.
        /// </summary>
        public static void Register(string language, IEnumerable<KeyValuePair<string, string>> translations)
        {
            var code = LanguageCodes.Normalize(language);
            if (code == LanguageCodes.Auto || translations == null)
                return;
            lock (Gate)
            {
                if (!Host.TryGetValue(code, out var table))
                    Host[code] = table = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var pair in translations)
                {
                    if (!string.IsNullOrEmpty(pair.Key) && !string.IsNullOrEmpty(pair.Value))
                        table[pair.Key] = pair.Value;
                }
                if (code == _language)
                    _current = Merged(code);
            }
        }

        /// <summary>
        /// Marks an English text that is translated later, when it is shown (default values of properties, where <see cref="T"/> cannot be called
        /// because the language is not chosen yet). Returns the text as is; the translation-table check counts such marks like <see cref="T"/>.
        /// </summary>
        public static string K(string english) => english;

        /// <summary>The text in the current language, looked up by its English original.</summary>
        public static string T(string english)
        {
            if (string.IsNullOrEmpty(english))
                return english;
            var table = Volatile.Read(ref _current);
            return table != null && table.TryGetValue(english, out var translated) ? translated : english;
        }

        /// <summary>Text with placeholders: <c>Loc.F("Delete chat “{0}”?", title)</c>. The template is translated, not the finished string.</summary>
        public static string F(string englishFormat, params object[] args) =>
            string.Format(CultureInfo.CurrentCulture, T(englishFormat), args);

        /// <summary>Whether the built-in table of the language holds a translation of the text (for the completeness tests).</summary>
        internal static bool HasBuiltinTranslation(string language, string english)
        {
            lock (Gate)
                return BuiltinTable(language).ContainsKey(english);
        }

        /// <summary>The Windows UI language of the current user, for the "auto" choice.</summary>
        public static string SystemLanguage() => CultureInfo.CurrentUICulture.Name;

        private static Dictionary<string, string> BuiltinTable(string code)
        {
            if (!Builtin.TryGetValue(code, out var table))
                Builtin[code] = table = Translations.Load(code);
            return table;
        }

        /// <summary>Built-in translations plus the host's; null for English without host entries (the text is returned as written).</summary>
        private static Dictionary<string, string> Merged(string code)
        {
            var builtin = BuiltinTable(code);
            Host.TryGetValue(code, out var host);
            if (builtin.Count == 0 && (host == null || host.Count == 0))
                return null;
            var merged = new Dictionary<string, string>(builtin, StringComparer.Ordinal);
            if (host != null)
            {
                foreach (var pair in host)
                    merged[pair.Key] = pair.Value;
            }
            return merged;
        }
    }
}
