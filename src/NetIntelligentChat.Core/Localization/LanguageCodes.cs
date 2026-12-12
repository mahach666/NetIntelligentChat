using System;
using System.Collections.Generic;
using System.Linq;

namespace NetIntelligentChat.Core.Localization
{
    /// <summary>A language the chat interface is available in.</summary>
    public sealed class LanguageInfo
    {
        internal LanguageInfo(string code, string nativeName, string englishName)
        {
            Code = code;
            NativeName = nativeName;
            EnglishName = englishName;
        }

        /// <summary>Language code stored in the settings: <c>en</c>, <c>ru</c>, <c>zh-Hans</c>, and so on.</summary>
        public string Code { get; }

        /// <summary>The language's name in the language itself, as shown in the language list.</summary>
        public string NativeName { get; }

        /// <summary>The language's name in English. The system prompt uses it to ask the model for replies in that language.</summary>
        public string EnglishName { get; }
    }

    /// <summary>
    /// Codes of the interface languages. <c>auto</c> is not a language but a choice: follow the host application's language, then Windows.
    /// </summary>
    public static class LanguageCodes
    {
        public const string Auto = "auto";
        public const string English = "en";
        public const string Russian = "ru";
        public const string Spanish = "es";
        public const string Portuguese = "pt";
        public const string French = "fr";
        public const string German = "de";
        public const string ChineseSimplified = "zh-Hans";
        public const string Japanese = "ja";
        public const string Korean = "ko";
        public const string Italian = "it";

        /// <summary>Languages that have built-in translations, in the order of the language list. English is the source language of every text.</summary>
        public static readonly IReadOnlyList<LanguageInfo> Languages = new[]
        {
            new LanguageInfo(English, "English", "English"),
            new LanguageInfo(Russian, "Русский", "Russian"),
            new LanguageInfo(Spanish, "Español", "Spanish"),
            new LanguageInfo(Portuguese, "Português (Brasil)", "Portuguese"),
            new LanguageInfo(French, "Français", "French"),
            new LanguageInfo(German, "Deutsch", "German"),
            new LanguageInfo(ChineseSimplified, "简体中文", "Simplified Chinese"),
            new LanguageInfo(Japanese, "日本語", "Japanese"),
            new LanguageInfo(Korean, "한국어", "Korean"),
            new LanguageInfo(Italian, "Italiano", "Italian"),
        };

        /// <summary>Codes of <see cref="Languages"/>.</summary>
        public static readonly IReadOnlyList<string> Supported = Languages.Select(language => language.Code).ToArray();

        /// <summary>
        /// Brings a value from the settings file to a supported code (<c>en</c>, <c>ru</c>, <c>zh-Hans</c>, …, case-insensitive) or to <c>auto</c>.
        /// Anything else, including a culture name such as <c>en-US</c>, means <c>auto</c>.
        /// </summary>
        public static string Normalize(string value)
        {
            var text = (value ?? "").Trim();
            foreach (var language in Languages)
            {
                if (string.Equals(language.Code, text, StringComparison.OrdinalIgnoreCase))
                    return language.Code;
            }
            return Auto;
        }

        /// <summary>The language's name in English (for the model), or English for an unknown code.</summary>
        public static string EnglishNameOf(string code)
        {
            var normalized = Normalize(code);
            return Languages.FirstOrDefault(language => language.Code == normalized)?.EnglishName ?? "English";
        }

        /// <summary>
        /// Interface language for a language or culture name (<c>ru</c>, <c>ru-RU</c>, <c>en-US</c>, <c>zh-CN</c>, <c>uk</c>). Ukrainian, Belarusian and Kazakh map to
        /// Russian (people who use them usually read Russian), every Chinese variant maps to Simplified Chinese, other languages without
        /// a translation map to English. Null means the language is unknown (empty name or the invariant culture).
        /// </summary>
        public static string FromCulture(string name)
        {
            var text = (name ?? "").Trim();
            if (text.Length == 0)
                return null;
            var dash = text.IndexOfAny(new[] { '-', '_' });
            var language = (dash > 0 ? text.Substring(0, dash) : text).ToLowerInvariant();
            if (language == "iv" || language == "ivl")
                return null; // the invariant culture has no language
            switch (language)
            {
                case "ru":
                case "uk":
                case "be":
                case "kk":
                    return Russian;
                case "zh":
                    return ChineseSimplified;
                default:
                    var match = Languages.FirstOrDefault(info => info.Code == language);
                    return match != null ? match.Code : English;
            }
        }

        /// <summary>
        /// Which language to show: the user's explicit choice wins, then the host application's language, then the Windows language.
        /// An unknown host language is skipped; with nothing known the result is English, the language the texts are written in.
        /// </summary>
        public static string Resolve(string setting, string hostLanguage, string systemLanguage)
        {
            var chosen = Normalize(setting);
            if (chosen != Auto)
                return chosen;
            return FromCulture(hostLanguage) ?? FromCulture(systemLanguage) ?? English;
        }
    }
}
