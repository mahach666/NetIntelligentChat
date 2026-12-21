using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Tools;

namespace NetIntelligentChat.Core.Data
{
    /// <summary>Optional immutable backing for a set. Projection order is significant.</summary>
    public interface IDataSetPages
    {
        List<object[]> Read(int offset, int limit, string[] columns);
    }

    /// <summary>Optional sequential projection for data sources with row groups.</summary>
    public interface IDataSetScan
    {
        IEnumerable<object[]> Scan(string[] columns);
    }

    /// <summary>
    /// A table of results that the tools keep in the conversation's memory instead of putting the rows into the model's context.
    /// Values: a string, long, double, bool or null; dates are stored as ISO strings ("2026-12-10T21:04:10"), so they sort as text.
    /// </summary>
    public sealed class DataSet
    {
        public DataSet(string id, string title, string[] columns, List<object[]> rows)
        {
            Id = id;
            Title = title;
            Columns = columns;
            _rows = rows;
            CreatedUtc = DateTime.UtcNow;
        }

        public string Id { get; }
        public string Title { get; }
        public string[] Columns { get; }
        private readonly object _gate = new object();
        private List<object[]> _rows;
        private IDataSetPages _pages;
        private readonly int _count;

        internal DataSet(string id, string title, string[] columns, int count, IDataSetPages pages)
            : this(id, title, columns, null)
        {
            _pages = pages;
            _count = count;
        }

        internal IDataSetScan Scanner
        {
            get { lock (_gate) return _pages as IDataSetScan; }
        }

        public int RowCount => _rows?.Count ?? _count;

        // Preserve the mutable list contract for consumers that need the entire set.
        public List<object[]> Rows
        {
            get
            {
                lock (_gate)
                {
                    if (_pages != null)
                    {
                        _rows = _pages.Read(0, _count, Columns);
                        _pages = null;
                    }
                    return _rows;
                }
            }
        }

        public List<object[]> ReadPage(int offset, int limit, string[] columns = null)
        {
            if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
            if (limit < 0) throw new ArgumentOutOfRangeException(nameof(limit));
            var indexes = columns?.Select(ColumnIndex).ToArray();
            lock (_gate)
            {
                if (_pages != null)
                    return _pages.Read(offset, limit, indexes == null ? Columns : indexes.Select(i => Columns[i]).ToArray());
                var page = _rows.Skip(offset).Take(limit);
                return indexes == null ? page.ToList() : page.Select(row => indexes.Select(i => row[i]).ToArray()).ToList();
            }
        }
        public DateTime CreatedUtc { get; }

        /// <summary>The column index by name (case-insensitive). An unknown column is an error listing the real ones.</summary>
        public int ColumnIndex(string name)
        {
            var index = TryColumnIndex(name);
            if (index < 0)
                throw new ToolFailure("Set " + Id + " has no column “" + name + "”. Available: " + string.Join(", ", Columns) + ".");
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

        /// <summary>The values of one column as strings (empty ones are skipped).</summary>
        public List<string> Column(string name)
        {
            var index = ColumnIndex(name);
            var scanner = Scanner;
            if (scanner != null)
                return scanner.Scan(new[] { Columns[index] }).Select(r => Cells.Text(r[0])).Where(t => t.Length > 0).ToList();
            return Rows.Select(r => Cells.Text(r[index])).Where(t => t.Length > 0).ToList();
        }
    }

    /// <summary>Parsing and comparing cell values.</summary>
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

        // Converting adjacent Int64 identifiers to double can make them compare equal.
        internal static bool TryInteger(object value, out long integer)
        {
            switch (value)
            {
                case long l: integer = l; return true;
                case int i: integer = i; return true;
                case string s: return long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out integer);
                default: integer = 0; return false;
            }
        }

        /// <summary>Empty ones first; two numbers are compared as numbers, the rest as text ignoring case.</summary>
        public static int Compare(object a, object b)
        {
            var emptyA = IsEmpty(a);
            var emptyB = IsEmpty(b);
            if (emptyA || emptyB)
                return emptyA == emptyB ? 0 : (emptyA ? -1 : 1);
            if (TryInteger(a, out var left) && TryInteger(b, out var right))
                return left.CompareTo(right);
            if (TryNumber(a, out var x) && TryNumber(b, out var y))
                return x.CompareTo(y);
            return string.Compare(Text(a), Text(b), StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Converts a JSON value to a cell value.</summary>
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

    /// <summary>The store of one conversation's sets. Old sets are evicted when there are more than the limit or too many rows.</summary>
    public sealed class DataSetStore
    {
        public const int MaxSets = 12;
        public const int MaxRowsPerSet = 20000;
        public const int MaxTotalRows = 100000;

        private readonly object _gate = new object();
        private readonly List<DataSet> _sets = new List<DataSet>();
        private int _counter;

        /// <summary>A conversation can opt into paged storage. Returning null keeps the original in-memory rows.</summary>
        public Func<string[], IReadOnlyList<object[]>, IDataSetPages> PageFactory { get; set; }

        /// <summary>Adds a set. If there are more rows than the limit, the extra ones are dropped (<paramref name="truncated"/> reports it).</summary>
        public DataSet Add(string[] columns, IEnumerable<object[]> rows, string title, out bool truncated)
        {
            if (columns == null || columns.Length == 0)
                throw new ArgumentException("At least one column is needed.", nameof(columns));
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

            var pages = PageFactory?.Invoke(columns, list);
            lock (_gate)
            {
                var id = "s" + (++_counter);
                var set = pages == null ? new DataSet(id, title, columns, list) : new DataSet(id, title, columns, list.Count, pages);
                _sets.Add(set);
                while (_sets.Count > MaxSets || (_sets.Count > 1 && _sets.Sum(s => s.RowCount) > MaxTotalRows))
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
                    ? "No set specified (set)."
                    : "Set “" + id + "” not found" + (_sets.Count == 0 ? ": there are no sets in this conversation." : ". Available: " + string.Join(", ", _sets.Select(s => s.Id)) + ".")
                      + " Sets live until the end of the conversation; when space runs out, the old ones are deleted.");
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
    /// The current conversation's store for the application's tools. The conversation enters the scope before a tool call, so a host tool
    /// can put rows into a set without knowing the conversation or the window. Outside a conversation (an external engine, tests) there is no scope.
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

    /// <summary>Tool results as a set: the first rows in the result, the rest in the conversation's memory.</summary>
    public static class DataSetPublisher
    {
        public const int DefaultPreviewRows = 25;
        public const int InlineRowsWithoutStore = 50;
        public const int MaxCellChars = 160;

        /// <summary>
        /// Puts rows into the current conversation's set and returns the answer for the model: the set id, the total rows, the columns and the first rows.
        /// If there is no conversation, the rows are returned in the answer directly (no more than <see cref="InlineRowsWithoutStore"/>).
        /// </summary>
        public static JObject Publish(string[] columns, IList<object[]> rows, string title, int previewRows = DefaultPreviewRows, string note = null, bool extraTruncated = false)
        {
            var store = DataSetScope.Current;
            if (store == null)
            {
                var shown = rows.Take(InlineRowsWithoutStore).ToList();
                var inline = Page(null, columns, shown, 0, rows.Count);
                if (rows.Count > shown.Count || extraTruncated)
                    inline["note"] = "Showing the first " + shown.Count + " rows of " + rows.Count + (extraTruncated ? " (and these are not all that were found)" : "") + ".";
                return inline;
            }

            var set = store.Add(columns, rows, title, out var truncated);
            var result = Page(set.Id, set.Columns, set.ReadPage(0, previewRows), 0, set.RowCount);
            var notes = new List<string>();
            if (set.RowCount > previewRows)
                notes.Add("Showing the first " + previewRows + ". The rest is in set " + set.Id + ": set_view (pages), set_transform (filter, sort, group), set_export (file)");
            if (truncated || extraTruncated)
                notes.Add("The set is truncated to " + DataSetStore.MaxRowsPerSet + " rows" + (extraTruncated ? ": more were found, narrow the conditions" : ""));
            if (!string.IsNullOrEmpty(note))
                notes.Add(note);
            if (notes.Count > 0)
                result["note"] = string.Join(". ", notes) + ".";
            return result;
        }

        /// <summary>A page of a set for the answer: compact, rows as arrays.</summary>
        public static JObject Page(string setId, string[] columns, IList<object[]> rows, int offset, int total, string[] selectColumns = null)
        {
            var indexes = selectColumns == null
                ? Enumerable.Range(0, columns.Length).ToArray()
                : selectColumns.Select(c => Array.FindIndex(columns, x => string.Equals(x, c, StringComparison.OrdinalIgnoreCase))).ToArray();
            if (indexes.Any(i => i < 0))
                throw new ToolFailure("No such column. Available: " + string.Join(", ", columns) + ".");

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
