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
    /// <summary>Тесты, меняющие язык процесса, не должны идти рядом с другими: Loc один на процесс. Все они в одной коллекции и возвращают русский.</summary>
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
        public LocalizationTests() => Loc.Use("ru");

        public void Dispose() => Loc.Use("ru");

        [Theory]
        [InlineData("ru", "ru")]
        [InlineData("ru-RU", "ru")]
        [InlineData("uk-UA", "ru")]
        [InlineData("be", "ru")]
        [InlineData("kk-KZ", "ru")]
        [InlineData("en-US", "en")]
        [InlineData("en_GB", "en")]
        [InlineData("de-DE", "en")]
        [InlineData("zh-Hans-CN", "en")]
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
        // явный выбор пользователя важнее всего
        [InlineData("en", "ru-RU", "ru-RU", "en")]
        [InlineData("ru", "en-US", "en-US", "ru")]
        // «как в приложении»: язык хозяина, потом язык Windows
        [InlineData("auto", "en-US", "ru-RU", "en")]
        [InlineData("auto", "ru-RU", "en-US", "ru")]
        [InlineData("auto", null, "en-US", "en")]
        [InlineData("auto", "", "de-DE", "en")]
        // ничего не известно: основной язык текстов
        [InlineData("auto", null, null, "ru")]
        [InlineData("auto", "iv", "iv", "ru")]
        // мусор в настройках считается выбором «авто»
        [InlineData("klingon", "en-US", "ru-RU", "en")]
        [InlineData(null, null, "en-GB", "en")]
        public void Language_is_resolved_from_the_setting_then_the_host_then_windows(string setting, string host, string system, string expected)
        {
            Assert.Equal(expected, LanguageCodes.Resolve(setting, host, system));
        }

        [Fact]
        public void Russian_is_returned_as_written_and_english_comes_from_the_table()
        {
            Assert.Equal("Новый чат", Loc.T("Новый чат"));
            Loc.Use("en");
            Assert.Equal("New chat", Loc.T("Новый чат"));
            Assert.Equal("en", Loc.Language);
            Loc.Use("ru");
            Assert.Equal("Новый чат", Loc.T("Новый чат"));
        }

        [Fact]
        public void A_text_without_a_translation_is_shown_in_russian_not_empty()
        {
            Loc.Use("en");
            Assert.Equal("Этого текста нет в таблице", Loc.T("Этого текста нет в таблице"));
            Assert.Equal("Этого текста нет в таблице: 5", Loc.F("Этого текста нет в таблице: {0}", 5));
        }

        [Fact]
        public void Formatting_uses_the_translated_template()
        {
            Loc.Use("en");
            Assert.Equal("Model: gpt-5", Loc.F("Модель: {0}", "gpt-5"));
            Loc.Use("ru");
            Assert.Equal("Модель: gpt-5", Loc.F("Модель: {0}", "gpt-5"));
        }

        [Fact]
        public void Switching_the_language_raises_the_event_only_when_it_changes()
        {
            var raised = 0;
            EventHandler handler = (s, e) => raised++;
            Loc.Changed += handler;
            try
            {
                Loc.Use("ru");
                Assert.Equal(0, raised);
                Loc.Use("en");
                Loc.Use("en");
                Assert.Equal(1, raised);
                Loc.Use("auto"); // не язык: возвращает основной
                Assert.Equal(2, raised);
                Assert.Equal("ru", Loc.Language);
            }
            finally
            {
                Loc.Changed -= handler;
            }
        }

        [Fact]
        public void A_host_can_add_its_own_translations()
        {
            Loc.Register("en", new Dictionary<string, string> { ["Тест хозяина: тема"] = "Host test: theme" });
            Loc.Use("en");
            Assert.Equal("Host test: theme", Loc.T("Тест хозяина: тема"));
            Loc.Use("ru");
            Assert.Equal("Тест хозяина: тема", Loc.T("Тест хозяина: тема"));
        }

        [Fact]
        public void Tool_group_labels_and_hints_of_the_host_are_translated_when_read()
        {
            var group = new ChatToolGroup("g", "Группа хозяина для проверки", "Пояснение хозяина для проверки", true);
            Assert.Equal("Группа хозяина для проверки", group.Title);
            Loc.Register("en", new Dictionary<string, string>
            {
                ["Группа хозяина для проверки"] = "Host group for the test",
                ["Пояснение хозяина для проверки"] = "Host hint for the test",
            });
            Assert.Equal("Группа хозяина для проверки", group.Title); // язык пока русский
            Loc.Use("en");
            Assert.Equal("Host group for the test", group.Title);
            Assert.Equal("Host hint for the test", group.Hint);
            Assert.Null(new ChatToolGroup("h", "Без пояснения для проверки").Hint);
        }

        [Fact]
        public void Branding_texts_follow_the_language_and_host_values_use_the_host_table()
        {
            var branding = new ChatBranding();
            Assert.Equal("Чем помочь?", branding.WelcomeTitle);
            Loc.Use("en");
            Assert.Equal("How can I help?", branding.WelcomeTitle);

            branding.WelcomeSubtitle = "Свой текст хозяина без перевода";
            Assert.Equal("Свой текст хозяина без перевода", branding.WelcomeSubtitle);
            Loc.Register("en", new Dictionary<string, string> { ["Свой текст хозяина без перевода"] = "The host's own text" });
            Assert.Equal("The host's own text", branding.WelcomeSubtitle);

            var suggestion = new ChatSuggestion("Мои заметки", "Список", "Покажи", true);
            Loc.Register("en", new Dictionary<string, string> { ["Мои заметки"] = "My notes" });
            Assert.Equal("My notes", suggestion.Title);
            Assert.Equal("Покажи", suggestion.Prompt);
        }

        [Fact]
        public void The_chat_list_groups_and_status_words_follow_the_language()
        {
            Loc.Use("en");
            Assert.Equal("Today", NetIntelligentChat.Core.History.ChatListGrouping.Today);
            Assert.Equal("done", NetIntelligentChat.Core.Chat.ChatTexts.ToolStatus("completed"));
            Loc.Use("ru");
            Assert.Equal("Сегодня", NetIntelligentChat.Core.History.ChatListGrouping.Today);
            Assert.Equal("готово", NetIntelligentChat.Core.Chat.ChatTexts.ToolStatus("completed"));
        }

        [Fact]
        public void The_system_prompt_asks_for_english_replies_when_the_interface_is_english()
        {
            var profile = new ChatProfile { AppName = "Pilot" };
            Assert.Contains("Отвечай по-русски", NetIntelligentChat.Core.Chat.ChatPrompts.System(profile, null));
            Loc.Use("en");
            var english = NetIntelligentChat.Core.Chat.ChatPrompts.System(profile, null);
            Assert.Contains("Reply in English", english);
            Assert.DoesNotContain("Отвечай по-русски", english);

            var custom = NetIntelligentChat.Core.Chat.ChatPrompts.System(new ChatProfile { SystemPrompt = "Ты помощник по чертежам." }, null);
            Assert.Contains("Ты помощник по чертежам.", custom);
            Assert.Contains("Reply to the user in English", custom);
        }

        [Fact]
        public void Language_and_effort_settings_are_normalized_on_load_and_survive_a_save()
        {
            using (var dir = new TempDirectory())
            {
                var path = Path.Combine(dir.Path, "settings.json");
                File.WriteAllText(path, "{\"Language\":\" EN \",\"ModelEfforts\":{\"p1/gpt-5\":\"HIGH\",\"p1/old\":\"turbo\"},\"AllowUnattendedWrites\":true}");
                var store = new ChatSettingsStore(path, new TestProtector());

                var loaded = store.Load();
                Assert.Equal("en", loaded.Language);
                Assert.Equal("high", loaded.GetEffort("p1", "gpt-5"));
                Assert.Equal("", loaded.GetEffort("p1", "old")); // незнакомое значение не уходит провайдеру
                Assert.True(loaded.AllowUnattendedWrites);

                File.WriteAllText(path, "{\"Language\":\"что-то\"}");
                Assert.Equal("auto", store.Load().Language);

                loaded.SetEffort("p1", "gpt-5", "medium");
                store.Save(loaded);
                Assert.Equal("medium", store.Load().GetEffort("p1", "gpt-5"));
            }
        }
    }

    /// <summary>
    /// Сверка кода с таблицей английских текстов: русский текст в Loc.T, Loc.F и Loc.K обязан иметь перевод, а лишних записей в таблице быть не должно.
    /// Без такой проверки новый текст молча остался бы русским в английском интерфейсе.
    /// </summary>
    public sealed class EnglishTableTests
    {
        private static readonly Regex Call = new Regex(@"Loc\.(?:T|F|K)\(\s*""((?:[^""\\]|\\.)*)""", RegexOptions.Compiled);
        private static readonly Regex Placeholder = new Regex(@"\{(\d+)\}", RegexOptions.Compiled);
        private static readonly Regex Cyrillic = new Regex("[А-Яа-яЁё]", RegexOptions.Compiled);

        /// <summary>Тексты, которые код получает не литералом (из переменной или таблицы), поэтому поиск по Loc.T("…") их не видит.</summary>
        private static readonly HashSet<string> IndirectlyUsed = new HashSet<string>(StringComparer.Ordinal)
        {
        };

        private static string SourceRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "NetIntelligentChat.sln")))
                dir = dir.Parent;
            Assert.True(dir != null, "Не найден корень репозитория (NetIntelligentChat.sln).");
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

        /// <summary>Все русские тексты кода: ключ — текст, значение — где встретился (для понятного сообщения о провале).</summary>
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
                        if (Cyrillic.IsMatch(text) && !result.ContainsKey(text))
                            result[text] = relative + ":" + (i + 1);
                    }
                }
            }
            return result;
        }

        [Fact]
        public void Every_translatable_text_in_the_code_has_an_english_translation()
        {
            var missing = UsedTexts().Where(pair => !English.Entries.ContainsKey(pair.Key)).Select(pair => pair.Value + "  " + pair.Key).ToList();
            Assert.True(missing.Count == 0, "Нет английского перевода (добавьте в Core/Localization/English.*.cs):\n" + string.Join("\n", missing));
        }

        [Fact]
        public void The_english_table_has_no_texts_the_code_never_asks_for()
        {
            var used = UsedTexts();
            var extra = English.Entries.Keys.Where(key => !used.ContainsKey(key) && !IndirectlyUsed.Contains(key)).ToList();
            Assert.True(extra.Count == 0, "Лишние записи в таблице (русский текст в коде изменился или удалён):\n" + string.Join("\n", extra));
        }

        [Fact]
        public void The_english_table_has_no_duplicate_keys()
        {
            Assert.True(English.Duplicates.Count == 0, "Повторяются ключи:\n" + string.Join("\n", English.Duplicates));
        }

        [Fact]
        public void Translations_keep_the_same_format_placeholders_and_contain_no_russian()
        {
            var bad = new List<string>();
            foreach (var pair in English.Entries)
            {
                var ru = new HashSet<string>(Placeholder.Matches(pair.Key).Cast<Match>().Select(m => m.Value));
                var en = new HashSet<string>(Placeholder.Matches(pair.Value).Cast<Match>().Select(m => m.Value));
                if (!ru.SetEquals(en))
                    bad.Add("поля {n} не совпадают: " + pair.Key + " → " + pair.Value);
                if (Cyrillic.IsMatch(pair.Value))
                    bad.Add("в переводе остались русские буквы: " + pair.Value);
                if (string.IsNullOrWhiteSpace(pair.Value))
                    bad.Add("пустой перевод: " + pair.Key);
            }
            Assert.True(bad.Count == 0, string.Join("\n", bad));
        }
    }
}
