using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Localization;
using NetIntelligentChat.Core.Settings;
using Xunit;

namespace NetIntelligentChat.Core.Tests
{
    /// <summary>Tests that change the process language must not run side by side with others: Loc is one per process. They all share one collection and return to English.</summary>
    [CollectionDefinition("Loc", DisableParallelization = true)]
    public sealed class LocCollection
    {
    }

    internal sealed class TestProtector : ISecretProtector
    {
        public string Protect(string plain) => new string(plain.Reverse().ToArray());
        public string Unprotect(string protectedValue) => new string(protectedValue.Reverse().ToArray());
    }

    [Collection("Loc")]
    public sealed class LocalizationTests : IDisposable
    {
        public LocalizationTests() => Loc.Use("en");

        public void Dispose() => Loc.Use("en");

        [Theory]
        [InlineData("en", "en")]
        [InlineData("en-US", "en")]
        [InlineData("en_GB", "en")]
        [InlineData("ru", "ru")]
        [InlineData("ru-RU", "ru")]
        [InlineData("uk-UA", "ru")]
        [InlineData("be", "ru")]
        [InlineData("kk-KZ", "ru")]
        [InlineData("de-DE", "de")]
        [InlineData("es-MX", "es")]
        [InlineData("pt-PT", "pt")]
        [InlineData("fr-CA", "fr")]
        [InlineData("ja-JP", "ja")]
        [InlineData("ko-KR", "ko")]
        [InlineData("it-IT", "it")]
        [InlineData("zh-Hans-CN", "zh-Hans")]
        [InlineData("zh-TW", "zh-Hans")]
        [InlineData("pl-PL", "en")]
        [InlineData("hi-IN", "en")]
        public void Culture_names_map_to_a_supported_language(string culture, string expected)
        {
            Assert.Equal(expected, LanguageCodes.FromCulture(culture));
        }

        [Theory]
        [InlineData("")]
        [InlineData(null)]
        [InlineData("   ")]
        [InlineData("iv")]
        public void An_unknown_or_invariant_culture_has_no_language(string culture)
        {
            Assert.Null(LanguageCodes.FromCulture(culture));
        }

        [Theory]
        [InlineData("en", "en")]
        [InlineData(" RU ", "ru")]
        [InlineData("ZH-hans", "zh-Hans")]
        [InlineData("auto", "auto")]
        [InlineData("en-US", "auto")] // a culture name is not a language code
        [InlineData("klingon", "auto")]
        [InlineData("", "auto")]
        [InlineData(null, "auto")]
        public void A_stored_value_is_normalized_to_a_code_or_auto(string value, string expected)
        {
            Assert.Equal(expected, LanguageCodes.Normalize(value));
        }

        [Theory]
        // the user's explicit choice wins
        [InlineData("en", "ru-RU", "ru-RU", "en")]
        [InlineData("ru", "en-US", "en-US", "ru")]
        [InlineData("de", "en-US", "ru-RU", "de")]
        // "like the application": the host's language, then the Windows language
        [InlineData("auto", "en-US", "ru-RU", "en")]
        [InlineData("auto", "ru-RU", "en-US", "ru")]
        [InlineData("auto", null, "es-ES", "es")]
        [InlineData("auto", "", "de-DE", "de")]
        // nothing is known: English, the language the texts are written in
        [InlineData("auto", null, null, "en")]
        [InlineData("auto", "iv", "iv", "en")]
        // garbage in the settings counts as "auto"
        [InlineData("klingon", "ja-JP", "ru-RU", "ja")]
        [InlineData(null, null, "en-GB", "en")]
        public void Language_is_resolved_from_the_setting_then_the_host_then_windows(string setting, string host, string system, string expected)
        {
            Assert.Equal(expected, LanguageCodes.Resolve(setting, host, system));
        }

        [Fact]
        public void The_language_list_has_unique_codes_and_native_names()
        {
            Assert.Equal(LanguageCodes.Languages.Count, LanguageCodes.Languages.Select(l => l.Code).Distinct().Count());
            Assert.Equal("en", LanguageCodes.Languages[0].Code);
            Assert.All(LanguageCodes.Languages, l => Assert.False(string.IsNullOrWhiteSpace(l.NativeName) || string.IsNullOrWhiteSpace(l.EnglishName)));
            Assert.Equal("Russian", LanguageCodes.EnglishNameOf("ru"));
            Assert.Equal("English", LanguageCodes.EnglishNameOf("nonsense"));
        }

        [Fact]
        public void English_is_returned_as_written_and_other_languages_come_from_the_table()
        {
            Assert.Equal("New chat", Loc.T("New chat"));
            Loc.Use("ru");
            Assert.Equal("Новый чат", Loc.T("New chat"));
            Assert.Equal("ru", Loc.Language);
            Loc.Use("de");
            Assert.Equal("Neuer Chat", Loc.T("New chat"));
            Loc.Use("en");
            Assert.Equal("New chat", Loc.T("New chat"));
        }

        [Fact]
        public void A_text_without_a_translation_is_shown_in_english_not_empty()
        {
            Loc.Use("ru");
            Assert.Equal("This text is not in the table", Loc.T("This text is not in the table"));
            Assert.Equal("This text is not in the table: 5", Loc.F("This text is not in the table: {0}", 5));
        }

        [Fact]
        public void Formatting_uses_the_translated_template()
        {
            Loc.Use("ru");
            Assert.Equal("Модель: gpt-5", Loc.F("Model: {0}", "gpt-5"));
            Loc.Use("en");
            Assert.Equal("Model: gpt-5", Loc.F("Model: {0}", "gpt-5"));
        }

        [Fact]
        public void Switching_the_language_raises_the_event_only_when_it_changes()
        {
            var raised = 0;
            EventHandler handler = (s, e) => raised++;
            Loc.Changed += handler;
            try
            {
                Loc.Use("en");
                Assert.Equal(0, raised);
                Loc.Use("ru");
                Loc.Use("ru");
                Assert.Equal(1, raised);
                Loc.Use("auto"); // not a language: falls back to English
                Assert.Equal(2, raised);
                Assert.Equal("en", Loc.Language);
            }
            finally
            {
                Loc.Changed -= handler;
            }
        }

        [Fact]
        public void A_host_can_add_its_own_translations()
        {
            Loc.Register("ru", new Dictionary<string, string> { ["Host test: theme"] = "Тест хозяина: тема" });
            Loc.Use("ru");
            Assert.Equal("Тест хозяина: тема", Loc.T("Host test: theme"));
            Loc.Use("en");
            Assert.Equal("Host test: theme", Loc.T("Host test: theme"));
        }

        [Fact]
        public void A_host_translation_registered_while_its_language_is_active_applies_at_once()
        {
            Loc.Use("fr");
            Assert.Equal("Host text shown live", Loc.T("Host text shown live"));
            Loc.Register("fr", new Dictionary<string, string> { ["Host text shown live"] = "Texte de l’hôte affiché en direct" });
            Assert.Equal("Texte de l’hôte affiché en direct", Loc.T("Host text shown live"));
            Assert.Equal("Nouveau chat", Loc.T("New chat")); // built-in entries are kept
        }

        [Fact]
        public void A_host_translation_overrides_a_built_in_one()
        {
            Loc.Register("es", new Dictionary<string, string> { ["Mode"] = "Modo (host)" });
            Loc.Use("es");
            Assert.Equal("Modo (host)", Loc.T("Mode"));
            Loc.Register("es", new Dictionary<string, string> { ["Mode"] = "Modo" });
            Assert.Equal("Modo", Loc.T("Mode"));
        }

        [Fact]
        public void Tool_group_labels_and_hints_of_the_host_are_translated_when_read()
        {
            var group = new ChatToolGroup("g", "Host group for the check", "Host hint for the check", true);
            Assert.Equal("Host group for the check", group.Title);
            Loc.Register("ru", new Dictionary<string, string>
            {
                ["Host group for the check"] = "Группа хозяина для проверки",
                ["Host hint for the check"] = "Пояснение хозяина для проверки",
            });
            Assert.Equal("Host group for the check", group.Title); // the language is still English
            Loc.Use("ru");
            Assert.Equal("Группа хозяина для проверки", group.Title);
            Assert.Equal("Пояснение хозяина для проверки", group.Hint);
            Assert.Null(new ChatToolGroup("h", "Group without a hint for the check").Hint);
        }

        [Fact]
        public void Branding_texts_follow_the_language_and_host_values_use_the_host_table()
        {
            var branding = new ChatBranding();
            Assert.Equal("How can I help?", branding.WelcomeTitle);
            Loc.Use("ru");
            Assert.Equal("Чем помочь?", branding.WelcomeTitle);

            branding.WelcomeSubtitle = "The host's own text without a translation";
            Assert.Equal("The host's own text without a translation", branding.WelcomeSubtitle);
            Loc.Register("ru", new Dictionary<string, string> { ["The host's own text without a translation"] = "Свой текст хозяина" });
            Assert.Equal("Свой текст хозяина", branding.WelcomeSubtitle);

            var suggestion = new ChatSuggestion("My notes", "List", "Show", true);
            Loc.Register("ru", new Dictionary<string, string> { ["My notes"] = "Мои заметки" });
            Assert.Equal("Мои заметки", suggestion.Title);
            Assert.Equal("Show", suggestion.Prompt);
        }

        [Fact]
        public void The_chat_list_groups_and_status_words_follow_the_language()
        {
            Assert.Equal("Today", NetIntelligentChat.Core.History.ChatListGrouping.Today);
            Assert.Equal("done", NetIntelligentChat.Core.Chat.ChatTexts.ToolStatus("completed"));
            Loc.Use("ru");
            Assert.Equal("Сегодня", NetIntelligentChat.Core.History.ChatListGrouping.Today);
            Assert.Equal("готово", NetIntelligentChat.Core.Chat.ChatTexts.ToolStatus("completed"));
        }

        [Fact]
        public void The_system_prompt_asks_for_replies_in_the_interface_language()
        {
            var profile = new ChatProfile { AppName = "Pilot" };
            Assert.Contains("Reply to the user in English", NetIntelligentChat.Core.Chat.ChatPrompts.System(profile, null));
            Loc.Use("ru");
            var russian = NetIntelligentChat.Core.Chat.ChatPrompts.System(profile, null);
            Assert.Contains("Reply to the user in Russian", russian);
            Assert.DoesNotContain("in English", russian);
            Loc.Use("zh-Hans");
            Assert.Contains("Reply to the user in Simplified Chinese", NetIntelligentChat.Core.Chat.ChatPrompts.System(profile, null));

            var custom = NetIntelligentChat.Core.Chat.ChatPrompts.System(new ChatProfile { SystemPrompt = "You are a drawing assistant." }, null);
            Assert.Contains("You are a drawing assistant.", custom);
            Assert.Contains("Reply to the user in Simplified Chinese", custom);
        }

        [Fact]
        public void Language_and_effort_settings_are_normalized_on_load_and_survive_a_save()
        {
            using (var dir = new TempDirectory())
            {
                var path = Path.Combine(dir.Path, "settings.json");
                File.WriteAllText(path, "{\"Language\":\" DE \",\"ModelEfforts\":{\"p1/gpt-5\":\"HIGH\",\"p1/old\":\"turbo\"},\"AllowUnattendedWrites\":true}");
                var store = new ChatSettingsStore(path, new TestProtector());

                var loaded = store.Load();
                Assert.Equal("de", loaded.Language);
                Assert.Equal("high", loaded.GetEffort("p1", "gpt-5"));
                Assert.Equal("", loaded.GetEffort("p1", "old")); // an unknown value is never sent to the provider
                Assert.True(loaded.AllowUnattendedWrites);

                File.WriteAllText(path, "{\"Language\":\"something\"}");
                Assert.Equal("auto", store.Load().Language);

                loaded.SetEffort("p1", "gpt-5", "medium");
                store.Save(loaded);
                Assert.Equal("medium", store.Load().GetEffort("p1", "gpt-5"));
            }
        }
    }

    /// <summary>
    /// Checks the code against the translation tables: every English text in Loc.T, Loc.F and Loc.K must have a translation in every language,
    /// and a table must hold nothing extra. Without this check a new text would silently stay English in a translated interface.
    /// </summary>
    public sealed class TranslationTableTests
    {
        private static readonly Regex Call = new Regex(@"Loc\.(?:T|F|K)\(\s*""((?:[^""\\]|\\.)*)""", RegexOptions.Compiled);
        private static readonly Regex Placeholder = new Regex(@"\{(\d+)\}", RegexOptions.Compiled);
        private static readonly Regex Cyrillic = new Regex("[А-Яа-яЁё]", RegexOptions.Compiled);

        /// <summary>Texts the code gets not as a literal (from a variable or a table), so a search for Loc.T("…") does not see them.</summary>
        private static readonly HashSet<string> IndirectlyUsed = new HashSet<string>(StringComparer.Ordinal)
        {
        };

        public static IEnumerable<object[]> TranslatedLanguages() =>
            LanguageCodes.Supported.Where(code => code != LanguageCodes.English).Select(code => new object[] { code });

        private static string SourceRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "NetIntelligentChat.sln")))
                dir = dir.Parent;
            Assert.True(dir != null, "The repository root (NetIntelligentChat.sln) was not found.");
            return dir.FullName;
        }

        private static string Unescape(string literal)
        {
            var sb = new StringBuilder();
            for (var i = 0; i < literal.Length; i++)
            {
                var c = literal[i];
                if (c != '\\' || i + 1 >= literal.Length)
                {
                    sb.Append(c);
                    continue;
                }
                var next = literal[++i];
                switch (next)
                {
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '\'': sb.Append('\''); break;
                    case 'u': sb.Append((char)Convert.ToInt32(literal.Substring(i + 1, 4), 16)); i += 4; break;
                    default: sb.Append('\\').Append(next); break;
                }
            }
            return sb.ToString();
        }

        /// <summary>All translatable texts of the code: the key is the text, the value is where it was found (for a readable failure message).</summary>
        private static Dictionary<string, string> UsedTexts()
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            var root = Path.Combine(SourceRoot(), "src");
            foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
            {
                var relative = file.Substring(root.Length + 1);
                if (relative.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) || relative.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar))
                    continue;
                if (Path.GetFileName(file) == "Loc.cs")
                    continue;
                var lines = File.ReadAllLines(file, Encoding.UTF8);
                for (var i = 0; i < lines.Length; i++)
                {
                    foreach (Match match in Call.Matches(lines[i]))
                    {
                        var text = Unescape(match.Groups[1].Value);
                        if (text.Length > 0 && !result.ContainsKey(text))
                            result[text] = relative + ":" + (i + 1);
                    }
                }
            }
            return result;
        }

        [Fact]
        public void Texts_in_the_code_are_written_in_english()
        {
            var russian = UsedTexts().Where(pair => Cyrillic.IsMatch(pair.Key)).Select(pair => pair.Value + "  " + pair.Key).ToList();
            Assert.True(russian.Count == 0, "The key of Loc.T/Loc.F/Loc.K is the English text; put the Russian text into Translations/Russian.cs:\n" + string.Join("\n", russian));
        }

        [Fact]
        public void Every_supported_language_has_a_table()
        {
            foreach (var code in LanguageCodes.Supported.Where(code => code != LanguageCodes.English))
                Assert.True(Translations.Build(code) != null, "No translation table for the language " + code);
            Assert.Null(Translations.Build(LanguageCodes.English));
        }

        [Theory]
        [MemberData(nameof(TranslatedLanguages))]
        public void Every_translatable_text_in_the_code_has_a_translation(string language)
        {
            var table = Translations.Build(language);
            var missing = UsedTexts().Where(pair => !table.Any(entry => entry.Key == pair.Key)).Select(pair => pair.Value + "  " + pair.Key).ToList();
            Assert.True(missing.Count == 0, "No " + language + " translation (add it to Core/Localization/Translations):\n" + string.Join("\n", missing));
        }

        [Theory]
        [MemberData(nameof(TranslatedLanguages))]
        public void A_table_has_no_texts_the_code_never_asks_for(string language)
        {
            var used = UsedTexts();
            var extra = Translations.Build(language).Select(entry => entry.Key).Where(key => !used.ContainsKey(key) && !IndirectlyUsed.Contains(key)).ToList();
            Assert.True(extra.Count == 0, language + " table has extra entries (the English text in the code was changed or removed):\n" + string.Join("\n", extra));
        }

        [Theory]
        [MemberData(nameof(TranslatedLanguages))]
        public void A_table_has_no_duplicate_keys(string language)
        {
            var duplicates = Translations.Build(language).Duplicates;
            Assert.True(duplicates.Count == 0, "Duplicate keys in " + language + ":\n" + string.Join("\n", duplicates));
        }

        [Theory]
        [MemberData(nameof(TranslatedLanguages))]
        public void Translations_keep_the_same_format_placeholders(string language)
        {
            var bad = new List<string>();
            foreach (var pair in Translations.Build(language))
            {
                var source = new HashSet<string>(Placeholder.Matches(pair.Key).Cast<Match>().Select(m => m.Value));
                var translated = new HashSet<string>(Placeholder.Matches(pair.Value).Cast<Match>().Select(m => m.Value));
                if (!source.SetEquals(translated))
                    bad.Add("placeholders {n} differ: " + pair.Key + " → " + pair.Value);
                if (string.IsNullOrWhiteSpace(pair.Value))
                    bad.Add("empty translation: " + pair.Key);
                if (language != LanguageCodes.Russian && Cyrillic.IsMatch(pair.Value))
                    bad.Add("Cyrillic letters in a " + language + " translation: " + pair.Value);
            }
            Assert.True(bad.Count == 0, string.Join("\n", bad));
        }

        [Theory]
        [MemberData(nameof(TranslatedLanguages))]
        public void Translations_keep_markup_characters_that_the_interface_depends_on(string language)
        {
            // Texts that end with a colon, a space or an ellipsis are glued to a value or a field in the code; the translation must end the same way.
            var bad = new List<string>();
            foreach (var pair in Translations.Build(language))
            {
                if (pair.Key.EndsWith(" ", StringComparison.Ordinal) && !pair.Value.EndsWith(" ", StringComparison.Ordinal))
                    bad.Add("a trailing space was lost: [" + pair.Key + "] → [" + pair.Value + "]");
                if (pair.Key.StartsWith(" ", StringComparison.Ordinal) && !pair.Value.StartsWith(" ", StringComparison.Ordinal))
                    bad.Add("a leading space was lost: [" + pair.Key + "] → [" + pair.Value + "]");
                if (pair.Key.Count(ch => ch == '\n') != pair.Value.Count(ch => ch == '\n'))
                    bad.Add("line breaks differ: " + pair.Key);
            }
            Assert.True(bad.Count == 0, string.Join("\n", bad));
        }

        [Theory]
        [MemberData(nameof(TranslatedLanguages))]
        public void Translations_contain_no_question_marks_or_replacement_characters_the_english_text_does_not_have(string language)
        {
            // A table written through a non-UTF-8 code page turns letters into question marks and U+FFFD; keys and placeholders stay ASCII, so the other guards pass.
            var bad = new List<string>();
            foreach (var pair in Translations.Build(language))
            {
                if (pair.Value.IndexOf('\uFFFD') >= 0 || (pair.Key.IndexOf('?') < 0 && pair.Value.IndexOf('?') >= 0))
                    bad.Add(pair.Key + "  =>  " + pair.Value);
            }
            Assert.True(bad.Count == 0, "A " + language + " translation contains question marks or replacement characters (the file was likely saved in a non-UTF-8 code page):\n" + string.Join("\n", bad));
        }

        [Theory]
        [InlineData(LanguageCodes.Russian)]
        [InlineData(LanguageCodes.ChineseSimplified)]
        [InlineData(LanguageCodes.Japanese)]
        [InlineData(LanguageCodes.Korean)]
        public void Translations_of_non_latin_languages_keep_their_script(string language)
        {
            var bad = new List<string>();
            foreach (var pair in Translations.Build(language))
            {
                if (!HasScriptLetter(pair.Value, language))
                    bad.Add(pair.Key + "  =>  " + pair.Value);
            }
            Assert.True(bad.Count == 0, "A " + language + " translation has no letters of its own script (the file was likely saved in a non-UTF-8 code page):\n" + string.Join("\n", bad));
        }

        private static bool HasScriptLetter(string value, string language)
        {
            foreach (var c in value ?? "")
            {
                if (language == LanguageCodes.Russian && c >= '\u0400' && c <= '\u04FF')
                    return true;
                if ((language == LanguageCodes.ChineseSimplified || language == LanguageCodes.Japanese)
                    && (c >= '\u4E00' && c <= '\u9FFF'))
                    return true;
                if (language == LanguageCodes.Japanese && c >= '\u3040' && c <= '\u30FF')
                    return true;
                if (language == LanguageCodes.Korean && ((c >= '\uAC00' && c <= '\uD7AF') || (c >= '\u1100' && c <= '\u11FF') || (c >= '\u3130' && c <= '\u318F')))
                    return true;
            }
            return false;
        }
    }
}
