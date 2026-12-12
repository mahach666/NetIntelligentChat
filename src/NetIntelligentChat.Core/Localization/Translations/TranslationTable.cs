using System;
using System.Collections;
using System.Collections.Generic;

namespace NetIntelligentChat.Core.Localization
{
    /// <summary>
    /// One language's translations as a collection initializer: <c>{ "English text", "Translation" }</c>. The key is the English text
    /// exactly as written in <c>Loc.T</c>. Keys added twice are remembered so that a test can reject them.
    /// </summary>
    internal sealed class TranslationTable : IEnumerable<KeyValuePair<string, string>>
    {
        private readonly Dictionary<string, string> _entries = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly List<string> _duplicates = new List<string>();

        /// <summary>Keys that were added more than once (a mistake when moving texts around).</summary>
        public IReadOnlyList<string> Duplicates => _duplicates;

        public int Count => _entries.Count;

        public void Add(string english, string translation)
        {
            if (_entries.ContainsKey(english))
                _duplicates.Add(english);
            _entries[english] = translation;
        }

        public Dictionary<string, string> ToDictionary() => new Dictionary<string, string>(_entries, StringComparer.Ordinal);

        public IEnumerator<KeyValuePair<string, string>> GetEnumerator() => _entries.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    /// <summary>The built-in translation tables by language code. English is the source language and has no table.</summary>
    internal static class Translations
    {
        /// <summary>The table of a language, or an empty one for English and for codes without a table.</summary>
        internal static Dictionary<string, string> Load(string code) => Build(code)?.ToDictionary() ?? new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>The table as written in the source (with the list of duplicate keys), or null for languages without one.</summary>
        internal static TranslationTable Build(string code)
        {
            switch (code)
            {
                case LanguageCodes.Russian: return Russian.Build();
                case LanguageCodes.Spanish: return Spanish.Build();
                case LanguageCodes.Portuguese: return Portuguese.Build();
                case LanguageCodes.French: return French.Build();
                case LanguageCodes.German: return German.Build();
                case LanguageCodes.Italian: return Italian.Build();
                case LanguageCodes.ChineseSimplified: return ChineseSimplified.Build();
                case LanguageCodes.Japanese: return Japanese.Build();
                case LanguageCodes.Korean: return Korean.Build();
                default: return null;
            }
        }
    }
}
