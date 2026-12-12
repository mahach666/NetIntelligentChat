using System.Collections.Generic;

namespace NetIntelligentChat.Core.Localization
{
    /// <summary>
    /// Английские тексты интерфейса. Ключ — русский оригинал ровно так, как он написан в коде (<c>Loc.T("…")</c>), значение — перевод.
    /// Полнота таблицы проверяется тестом: каждый текст в <c>Loc.T</c> и <c>Loc.F</c> должен быть здесь, и в таблице не должно быть лишнего.
    /// </summary>
    internal static partial class English
    {
        /// <summary>Ключи, добавленные дважды (для теста: дубль значит ошибку при переносе).</summary>
        internal static readonly List<string> Duplicates = new List<string>();

        internal static readonly Dictionary<string, string> Entries = Build();

        private static Dictionary<string, string> Build()
        {
            var table = new Dictionary<string, string>(System.StringComparer.Ordinal);
            void Add(string russian, string english)
            {
                if (table.ContainsKey(russian))
                    Duplicates.Add(russian);
                table[russian] = english;
            }
            AddBranding(Add);
            AddInterface(Add);
            AddSettings(Add);
            AddTools(Add);
            AddWpf(Add);
            return table;
        }
    }
}
