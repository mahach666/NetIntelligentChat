using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Tools;

namespace NetIntelligentChat.Core.Data
{
    /// <summary>
    /// Таблица результатов, которую инструменты держат в памяти беседы вместо того, чтобы класть строки в контекст модели.
    /// Значения: строка, long, double, bool или null; даты хранятся строками ISO («2026-12-10T21:04:10»), поэтому сортируются как текст.
    /// </summary>
    public sealed class DataSet
    {
        public DataSet(string id, string title, string[] columns, List<object[]> rows)
        {
            Id = id;
            Title = title;
            Columns = columns;
            Rows = rows;
            CreatedUtc = DateTime.UtcNow;
        }

        public string Id { get; }
        public string Title { get; }
        public string[] Columns { get; }
        public List<object[]> Rows { get; }
        public DateTime CreatedUtc { get; }

        /// <summary>Номер колонки по имени (регистр не важен). Неизвестная колонка — ошибка с перечнем настоящих.</summary>
        public int ColumnIndex(string name)
        {
            var index = TryColumnIndex(name);
            if (index < 0)
                throw new ToolFailure("В наборе " + Id + " нет колонки «" + name + "». Есть: " + string.Join(", ", Columns) + ".");
            return index;
        }

        public int TryColumnIndex(string name)
        {
            for (var i = 0; i < Columns.Length; i++)
            {
                if (string.Equals(Columns[i], name, StringComparison.OrdinalIgnoreCase))
                    return i;
            }
            return -1;
        }

        /// <summary>Значения одной колонки как строки (пустые пропускаются).</summary>
        public List<string> Column(string name)
        {
            var index = ColumnIndex(name);
            return Rows.Select(r => Cells.Text(r[index])).Where(t => t.Length > 0).ToList();
        }
    }

    /// <summary>Разбор и сравнение значений ячеек.</summary>
    public static class Cells
    {
        public static string Text(object value)
        {
            switch (value)
            {
                case null: return "";
                case string s: return s;
                case double d: return d.ToString("R", CultureInfo.InvariantCulture);
                case bool b: return b ? "true" : "false";
                case IFormattable f: return f.ToString(null, CultureInfo.InvariantCulture);
                default: return value.ToString();
            }
        }

        public static bool TryNumber(object value, out double number)
        {
            switch (value)
            {
                case long l: number = l; return true;
                case int i: number = i; return true;
                case double d: number = d; return true;
                case decimal m: number = (double)m; return true;
                case string s:
                    return double.TryParse(s.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out number);
                default: number = 0; return false;
            }
        }

        public static bool IsEmpty(object value) => value == null || (value is string s && s.Length == 0);

        /// <summary>Пустые первыми; два числа сравниваются как числа, остальное как текст без учёта регистра.</summary>
        public static int Compare(object a, object b)
        {
            var emptyA = IsEmpty(a);
            var emptyB = IsEmpty(b);
            if (emptyA || emptyB)
                return emptyA == emptyB ? 0 : (emptyA ? -1 : 1);
            if (TryNumber(a, out var x) && TryNumber(b, out var y))
                return x.CompareTo(y);
            return string.Compare(Text(a), Text(b), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Приводит значение JSON к значению ячейки.</summary>
        public static object FromToken(JToken token)
        {
            if (token == null)
                return null;
            switch (token.Type)
            {
                case JTokenType.Null:
                case JTokenType.Undefined: return null;
                case JTokenType.Integer: return (long)token;
                case JTokenType.Float: return (double)token;
                case JTokenType.Boolean: return (bool)token;
                case JTokenType.Date: return ((DateTime)token).ToString("s", CultureInfo.InvariantCulture);
                case JTokenType.String: return (string)token;
                case JTokenType.Array: return string.Join("; ", ((JArray)token).Select(t => Text(FromToken(t))));
                default: return token.ToString(Newtonsoft.Json.Formatting.None);
            }
        }
    }

    /// <summary>Хранилище наборов одной беседы. Старые наборы вытесняются, когда их больше лимита или строк слишком много.</summary>
    public sealed class DataSetStore
    {
        public const int MaxSets = 12;
        public const int MaxRowsPerSet = 20000;
        public const int MaxTotalRows = 100000;

        private readonly object _gate = new object();
        private readonly List<DataSet> _sets = new List<DataSet>();
        private int _counter;

        /// <summary>Добавляет набор. Если строк больше предела, лишние отбрасываются (<paramref name="truncated"/> сообщает об этом).</summary>
        public DataSet Add(string[] columns, IEnumerable<object[]> rows, string title, out bool truncated)
        {
            if (columns == null || columns.Length == 0)
                throw new ArgumentException("Нужна хотя бы одна колонка.", nameof(columns));
            var list = new List<object[]>();
            truncated = false;
            foreach (var row in rows ?? Enumerable.Empty<object[]>())
            {
                if (list.Count >= MaxRowsPerSet)
                {
                    truncated = true;
                    break;
                }
                var padded = new object[columns.Length];
                Array.Copy(row, padded, Math.Min(row.Length, padded.Length));
                list.Add(padded);
            }

            lock (_gate)
            {
                var set = new DataSet("s" + (++_counter), title, columns, list);
                _sets.Add(set);
                while (_sets.Count > MaxSets || (_sets.Count > 1 && _sets.Sum(s => s.Rows.Count) > MaxTotalRows))
                    _sets.RemoveAt(0);
                return set;
            }
        }

        public DataSet Get(string id)
        {
            lock (_gate)
            {
                var set = _sets.FirstOrDefault(s => string.Equals(s.Id, (id ?? "").Trim(), StringComparison.OrdinalIgnoreCase));
                if (set != null)
                    return set;
                throw new ToolFailure(string.IsNullOrWhiteSpace(id)
                    ? "Не указан набор (set)."
                    : "Набор «" + id + "» не найден" + (_sets.Count == 0 ? ": наборов в этой беседе нет." : ". Есть: " + string.Join(", ", _sets.Select(s => s.Id)) + ".")
                      + " Наборы живут до конца беседы, при нехватке места старые удаляются.");
            }
        }

        public IReadOnlyList<DataSet> List()
        {
            lock (_gate)
                return _sets.ToList();
        }

        public bool Drop(string id)
        {
            lock (_gate)
                return _sets.RemoveAll(s => string.Equals(s.Id, (id ?? "").Trim(), StringComparison.OrdinalIgnoreCase)) > 0;
        }

        public void Clear()
        {
            lock (_gate)
                _sets.Clear();
        }
    }

    /// <summary>
    /// Хранилище текущей беседы для инструментов приложения. Беседа входит в область перед вызовом инструмента, поэтому инструмент хозяина
    /// может положить строки в набор, не зная ни беседы, ни окна. Вне беседы (внешний движок, тесты) области нет.
    /// </summary>
    public static class DataSetScope
    {
        private static readonly AsyncLocal<DataSetStore> Slot = new AsyncLocal<DataSetStore>();

        public static DataSetStore Current => Slot.Value;

        public static IDisposable Enter(DataSetStore store)
        {
            var previous = Slot.Value;
            Slot.Value = store;
            return new Restore(previous);
        }

        private sealed class Restore : IDisposable
        {
            private readonly DataSetStore _previous;

            public Restore(DataSetStore previous)
            {
                _previous = previous;
            }

            public void Dispose() => Slot.Value = _previous;
        }
    }

    /// <summary>Ответы инструментов в виде набора: первые строки в ответе, остальное в памяти беседы.</summary>
    public static class DataSetPublisher
    {
        public const int DefaultPreviewRows = 25;
        public const int InlineRowsWithoutStore = 50;
        public const int MaxCellChars = 160;

        /// <summary>
        /// Кладёт строки в набор текущей беседы и возвращает ответ для модели: id набора, всего строк, колонки и первые строки.
        /// Если беседы нет, строки отдаются в ответе напрямую (не больше <see cref="InlineRowsWithoutStore"/>).
        /// </summary>
        public static JObject Publish(string[] columns, IList<object[]> rows, string title, int previewRows = DefaultPreviewRows, string note = null, bool extraTruncated = false)
        {
            var store = DataSetScope.Current;
            if (store == null)
            {
                var shown = rows.Take(InlineRowsWithoutStore).ToList();
                var inline = Page(null, columns, shown, 0, rows.Count);
                if (rows.Count > shown.Count || extraTruncated)
                    inline["note"] = "Показаны первые " + shown.Count + " строк из " + rows.Count + (extraTruncated ? " (и это не все найденные)" : "") + ".";
                return inline;
            }

            var set = store.Add(columns, rows, title, out var truncated);
            var result = Page(set.Id, set.Columns, set.Rows.Take(previewRows).ToList(), 0, set.Rows.Count);
            var notes = new List<string>();
            if (set.Rows.Count > previewRows)
                notes.Add("Показаны первые " + previewRows + ". Остальное в наборе " + set.Id + ": set_view (страницы), set_transform (фильтр, сортировка, группировка), set_export (файл)");
            if (truncated || extraTruncated)
                notes.Add("Набор обрезан до " + DataSetStore.MaxRowsPerSet + " строк" + (extraTruncated ? ": найдено больше, сузь условия" : ""));
            if (!string.IsNullOrEmpty(note))
                notes.Add(note);
            if (notes.Count > 0)
                result["note"] = string.Join(". ", notes) + ".";
            return result;
        }

        /// <summary>Страница набора для ответа: компактно, строки массивами.</summary>
        public static JObject Page(string setId, string[] columns, IList<object[]> rows, int offset, int total, string[] selectColumns = null)
        {
            var indexes = selectColumns == null
                ? Enumerable.Range(0, columns.Length).ToArray()
                : selectColumns.Select(c => Array.FindIndex(columns, x => string.Equals(x, c, StringComparison.OrdinalIgnoreCase))).ToArray();
            if (indexes.Any(i => i < 0))
                throw new ToolFailure("Нет такой колонки. Есть: " + string.Join(", ", columns) + ".");

            var result = new JObject();
            if (setId != null)
                result["set"] = setId;
            result["total"] = total;
            result["columns"] = new JArray(indexes.Select(i => columns[i]));
            if (offset > 0)
                result["offset"] = offset;
            result["rows"] = new JArray(rows.Select(r => new JArray(indexes.Select(i => Cell(r[i])))));
            return result;
        }

        private static JToken Cell(object value)
        {
            switch (value)
            {
                case null: return JValue.CreateNull();
                case long l: return l;
                case double d: return d;
                case bool b: return b;
                default:
                    var text = Cells.Text(value);
                    return text.Length > MaxCellChars ? text.Substring(0, MaxCellChars) + "…" : text;
            }
        }
    }
}
