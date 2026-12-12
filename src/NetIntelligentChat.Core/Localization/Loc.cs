using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;

namespace NetIntelligentChat.Core.Localization
{
    /// <summary>Коды языков интерфейса. «auto» не язык, а выбор: взять язык хозяина (Pilot) или Windows.</summary>
    public static class LanguageCodes
    {
        public const string Auto = "auto";
        public const string Russian = "ru";
        public const string English = "en";

        /// <summary>Языки, на которых есть тексты. Русский основной: тексты в исходниках написаны по-русски, перевод ищется по ним.</summary>
        public static readonly IReadOnlyList<string> Supported = new[] { Russian, English };

        /// <summary>Приводит значение из файла настроек к «auto», «ru» или «en».</summary>
        public static string Normalize(string value)
        {
            var text = (value ?? "").Trim().ToLowerInvariant();
            return text == Russian || text == English ? text : Auto;
        }

        /// <summary>
        /// Язык интерфейса по названию языка или культуры («ru», «ru-RU», «en-US», «uk»). Русский и соседние языки, на которых
        /// привычно читают по-русски (украинский, белорусский, казахский), дают русский, остальные английский. null: язык неизвестен.
        /// </summary>
        public static string FromCulture(string name)
        {
            var text = (name ?? "").Trim();
            if (text.Length == 0)
                return null;
            var dash = text.IndexOfAny(new[] { '-', '_' });
            var language = (dash > 0 ? text.Substring(0, dash) : text).ToLowerInvariant();
            if (language == "iv" || language == "ivl")
                return null; // инвариантная культура: языка нет
            switch (language)
            {
                case "ru":
                case "uk":
                case "be":
                case "kk":
                    return Russian;
                default:
                    return English;
            }
        }

        /// <summary>
        /// Какой язык показать: явный выбор пользователя («ru», «en») важнее всего, затем язык хозяина (клиент Pilot), затем язык Windows.
        /// Неизвестный язык хозяина пропускается, а неизвестный язык Windows даёт русский (основной язык текстов).
        /// </summary>
        public static string Resolve(string setting, string hostLanguage, string systemLanguage)
        {
            var chosen = Normalize(setting);
            if (chosen != Auto)
                return chosen;
            return FromCulture(hostLanguage) ?? FromCulture(systemLanguage) ?? Russian;
        }
    }

    /// <summary>
    /// Тексты интерфейса на выбранном языке. Ключом служит русский текст, как он написан в коде: <c>Loc.T("Новый чат")</c>. Для русского
    /// интерфейса возвращается он же, для английского его перевод; текст без перевода показывается по-русски, а не пустым.
    /// Хозяин добавляет переводы своих текстов (<see cref="Register"/>), в том числе тех, что передаёт профилю (<c>ChatBranding</c>).
    /// Язык один на процесс: чат живёт в одном приложении, а окна и вкладка берут язык отсюда.
    /// </summary>
    public static class Loc
    {
        private static readonly object Gate = new object();
        private static readonly Dictionary<string, Dictionary<string, string>> Tables = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
        private static Dictionary<string, string> _current;
        private static string _language = LanguageCodes.Russian;

        static Loc()
        {
            Tables[LanguageCodes.English] = new Dictionary<string, string>(English.Entries, StringComparer.Ordinal);
        }

        /// <summary>Код текущего языка: «ru» или «en».</summary>
        public static string Language => Volatile.Read(ref _language);

        public static bool IsRussian => Language == LanguageCodes.Russian;

        /// <summary>Язык сменился (после <see cref="Use"/> с другим языком). Окна перестраивают свои подписи.</summary>
        public static event EventHandler Changed;

        /// <summary>Выбирает язык интерфейса. Неизвестный код даёт русский.</summary>
        public static void Use(string language)
        {
            var code = LanguageCodes.Normalize(language);
            if (code == LanguageCodes.Auto)
                code = LanguageCodes.Russian;
            bool changed;
            lock (Gate)
            {
                changed = code != _language;
                _language = code;
                _current = Tables.TryGetValue(code, out var table) ? table : null;
            }
            if (changed)
                Changed?.Invoke(null, EventArgs.Empty);
        }

        /// <summary>Добавляет переводы хозяина. Ключ — русский текст, значение — перевод; одинаковые ключи перезаписываются.</summary>
        public static void Register(string language, IEnumerable<KeyValuePair<string, string>> translations)
        {
            var code = LanguageCodes.Normalize(language);
            if (code == LanguageCodes.Auto || code == LanguageCodes.Russian || translations == null)
                return;
            lock (Gate)
            {
                if (!Tables.TryGetValue(code, out var table))
                    Tables[code] = table = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var pair in translations)
                {
                    if (!string.IsNullOrEmpty(pair.Key) && !string.IsNullOrEmpty(pair.Value))
                        table[pair.Key] = pair.Value;
                }
                if (code == _language)
                    _current = table;
            }
        }

        /// <summary>
        /// Помечает русский текст, который переводится позже, в момент показа (значения по умолчанию в свойствах, где вызвать <see cref="T"/> нельзя:
        /// язык ещё не выбран). Возвращает текст как есть; проверка таблицы английских текстов учитывает такие пометки наравне с <see cref="T"/>.
        /// </summary>
        public static string K(string russian) => russian;

        /// <summary>Текст на текущем языке по русскому оригиналу.</summary>
        public static string T(string russian)
        {
            if (string.IsNullOrEmpty(russian))
                return russian;
            var table = Volatile.Read(ref _current);
            return table != null && table.TryGetValue(russian, out var translated) ? translated : russian;
        }

        /// <summary>Текст со вставками: <c>Loc.F("Удалить чат «{0}»?", title)</c>. Переводится шаблон, а не готовая строка.</summary>
        public static string F(string russianFormat, params object[] args) =>
            string.Format(CultureInfo.CurrentCulture, T(russianFormat), args);

        /// <summary>Есть ли у текста перевод на английский (для проверки полноты таблицы).</summary>
        internal static bool HasEnglish(string russian) => English.Entries.ContainsKey(russian);

        /// <summary>Язык Windows (язык интерфейса текущего пользователя) для режима «авто».</summary>
        public static string SystemLanguage() => CultureInfo.CurrentUICulture.Name;
    }
}
