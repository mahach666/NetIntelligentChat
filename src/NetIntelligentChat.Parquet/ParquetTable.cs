using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Parquet;
using Parquet.Data;
using Parquet.Schema;

namespace NetIntelligentChat.Parquet
{
    /// <summary>Internal result format shared by hosts. The caller owns the stream.</summary>
    public static class ParquetTable
    {
        public const int GroupSize = 1024;

        public static bool IsEnabled(string setting) =>
            string.Equals(setting?.Trim(), "true", StringComparison.OrdinalIgnoreCase) || setting?.Trim() == "1";

        /// <summary>Auto starts at one row group. Explicit true/false preserve the original overrides.</summary>
        public static bool ShouldStore(string setting, int rowCount)
        {
            if (rowCount <= 0) return false;
            return string.IsNullOrWhiteSpace(setting) || string.Equals(setting.Trim(), "auto", StringComparison.OrdinalIgnoreCase)
                ? rowCount >= GroupSize : IsEnabled(setting);
        }

        private const string FormatKey = "nic.table";
        private const string FormatVersion = "1";

        public static void Write(Stream target, string[] columns, IReadOnlyList<object[]> rows) =>
            Task.Run(() => WriteAsync(target, columns, rows)).GetAwaiter().GetResult();

        public static Page Read(Stream input, int offset, int limit, string[] columns = null) =>
            Task.Run(() => ReadAsync(input, offset, limit, columns, null)).GetAwaiter().GetResult();

        /// <summary>Like filtering the keys of a JSON object. Keep schema order and omit missing keys.</summary>
        public static Page ReadFields(Stream input, int offset, int limit, ISet<string> fields) =>
            Task.Run(() => ReadAsync(input, offset, limit, null, fields)).GetAwaiter().GetResult();

        public sealed class Page
        {
            public int Total { get; internal set; }
            public string[] Columns { get; internal set; }
            public List<object[]> Rows { get; } = new List<object[]>();
        }

        private static async Task WriteAsync(Stream target, string[] columns, IReadOnlyList<object[]> rows)
        {
            if (columns.Length == 0 || columns.Any(string.IsNullOrEmpty) || columns.Distinct().Count() != columns.Length)
                throw new ArgumentException("Column names must be non-empty and unique.", nameof(columns));
            if (rows.Any(r => r.Length != columns.Length))
                throw new ArgumentException("Row width does not match the schema.", nameof(rows));

            var metadata = new Dictionary<string, string> { [FormatKey] = FormatVersion };
            var fields = new DataField[columns.Length];
            var types = new Type[columns.Length];
            for (int c = 0; c < columns.Length; c++)
            {
                Type type = null;
                foreach (var row in rows)
                {
                    var current = row[c]?.GetType();
                    if (current == null) continue;
                    if (type != null && type != current) { type = typeof(object); break; }
                    type = current;
                }

                if (type == null) type = typeof(string);
                if (type == typeof(JRaw)) metadata["raw." + columns[c]] = "1";
                else if (type != typeof(string) && type != typeof(int) && type != typeof(long) &&
                    type != typeof(bool) && type != typeof(double))
                {
                    type = typeof(object);
                    metadata["json." + columns[c]] = "1";
                }
                types[c] = type;
                var physical = type == typeof(object) || type == typeof(JRaw) ? typeof(string) : type;
                fields[c] = new DataField(columns[c], physical, isNullable: true);
            }

            using var writer = await ParquetWriter.CreateAsync(new ParquetSchema(fields), target).ConfigureAwait(false);
            writer.CompressionMethod = CompressionMethod.Gzip;
            writer.CustomMetadata = metadata;
            for (var start = 0; start < rows.Count; start += GroupSize)
            {
                using var group = writer.CreateRowGroup();
                var size = Math.Min(GroupSize, rows.Count - start);
                for (var c = 0; c < fields.Length; c++)
                {
                    var values = Array.CreateInstance(fields[c].ClrNullableIfHasNullsType, size);
                    for (var i = 0; i < size; i++)
                    {
                        var value = rows[start + i][c];
                        if (value == null) continue;
                        if (types[c] == typeof(JRaw)) value = ((JRaw)value).Value;
                        else if (types[c] == typeof(object)) value = JsonConvert.SerializeObject(value);
                        values.SetValue(value, i);
                    }
                    await group.WriteColumnAsync(new DataColumn(fields[c], values)).ConfigureAwait(false);
                }
            }
        }

        private static async Task<Page> ReadAsync(Stream input, int offset, int limit, string[] columns, ISet<string> selected)
        {
            if (offset < 0) throw new ArgumentOutOfRangeException(nameof(offset));
            if (limit < 0) throw new ArgumentOutOfRangeException(nameof(limit));
            using var reader = await ParquetReader.CreateAsync(input, leaveStreamOpen: true).ConfigureAwait(false);
            var fields = ResolveFields(reader, columns, selected);
            var page = new Page { Columns = fields.Select(f => f.Name).ToArray() };
            for (var g = 0; g < reader.RowGroupCount; g++)
            {
                using var group = reader.OpenRowGroupReader(g);
                var count = checked((int)group.RowCount);
                if (count < 0 || count > GroupSize) throw new InvalidDataException("Invalid row group size.");
                var skip = Math.Max(0, offset - page.Total);
                page.Total = checked(page.Total + count);
                if (skip >= count || page.Rows.Count >= limit) continue;
                var take = Math.Min(limit - page.Rows.Count, count - skip);
                await AppendAsync(group, reader, fields, skip, take, page.Rows).ConfigureAwait(false);
            }
            return page;
        }

        private static DataField[] ResolveFields(ParquetReader reader, string[] columns, ISet<string> selected)
        {
            var metadata = reader.CustomMetadata;
            if (!metadata.TryGetValue(FormatKey, out var version) || version != FormatVersion)
                throw new InvalidDataException("Unsupported Parquet result format.");
            var all = reader.Schema.GetDataFields();
            var fields = selected == null ? all : all.Where(f => selected.Contains(f.Name)).ToArray();
            if (columns != null)
            {
                var byName = all.ToDictionary(f => f.Name, StringComparer.Ordinal);
                fields = columns.Select(c => byName.TryGetValue(c, out var f) ? f :
                    throw new ArgumentException("Unknown column: " + c, nameof(columns))).ToArray();
            }
            return fields;
        }

        /// <summary>Read a projection once, retaining at most one row group. The stream remains caller-owned.</summary>
        public static IEnumerable<object[]> Scan(Stream input, string[] columns)
        {
            using var reader = Task.Run(() => ParquetReader.CreateAsync(input, leaveStreamOpen: true)).GetAwaiter().GetResult();
            var fields = ResolveFields(reader, columns, null);
            for (var g = 0; g < reader.RowGroupCount; g++)
            {
                using var group = reader.OpenRowGroupReader(g);
                var count = checked((int)group.RowCount);
                if (count < 0 || count > GroupSize) throw new InvalidDataException("Invalid row group size.");
                var rows = new List<object[]>(count);
                if (fields.Length != 0)
                    Task.Run(() => AppendAsync(group, reader, fields, 0, count, rows)).GetAwaiter().GetResult();
                for (var i = 0; i < count; i++)
                    yield return fields.Length == 0 ? Array.Empty<object>() : rows[i];
            }
        }

        private static async Task AppendAsync(ParquetRowGroupReader group, ParquetReader reader,
            DataField[] fields, int skip, int take, List<object[]> rows)
        {
            var metadata = reader.CustomMetadata;
            var first = rows.Count;
            for (var i = 0; i < take; i++) rows.Add(new object[fields.Length]);
            for (var c = 0; c < fields.Length; c++)
            {
                var field = fields[c];
                var values = (await group.ReadColumnAsync(field).ConfigureAwait(false)).Data;
                var raw = metadata.ContainsKey("raw." + field.Name);
                var json = metadata.ContainsKey("json." + field.Name);
                for (var i = 0; i < take; i++)
                {
                    var value = values.GetValue(i + skip);
                    if (value != null && raw) value = new JRaw((string)value);
                    else if (value != null && json)
                        value = JsonConvert.DeserializeObject((string)value, new JsonSerializerSettings { DateParseHandling = DateParseHandling.None });
                    rows[first + i][c] = value;
                }
            }
        }
    }
}
