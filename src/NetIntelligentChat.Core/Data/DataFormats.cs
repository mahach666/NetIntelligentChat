using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Rpc;
using NetIntelligentChat.Core.Tools;

namespace NetIntelligentChat.Core.Data
{
    /// <summary>Reading and writing tables as CSV, JSON, JSON Lines and XLSX without external libraries.</summary>
    public static class DataFormats
    {
        public static readonly string[] WriteFormats = { "csv", "json", "jsonl", "xlsx" };
        public static readonly string[] ReadFormats = { "csv", "json", "jsonl", "xlsx" };

        private static readonly UTF8Encoding Utf8Bom = new UTF8Encoding(true);
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        public static string FormatFromPath(string path, string explicitFormat)
        {
            var format = (explicitFormat ?? "").Trim().ToLowerInvariant();
            if (format.Length == 0)
                format = Path.GetExtension(path ?? "").TrimStart('.').ToLowerInvariant();
            if (format == "txt" || format == "tsv")
                format = "csv";
            return format;
        }

        // ---- writing ----

        public static byte[] Write(string[] columns, IList<object[]> rows, string format, string delimiter)
        {
            switch (format)
            {
                case "csv": return WriteCsv(columns, rows, string.IsNullOrEmpty(delimiter) ? ";" : delimiter == "\\t" ? "\t" : delimiter);
                case "json": return Utf8.GetBytes(new JArray(rows.Select(r => RowObject(columns, r))).ToString(Newtonsoft.Json.Formatting.Indented));
                case "jsonl": return Utf8.GetBytes(string.Join("\n", rows.Select(r => RowObject(columns, r).ToString(Newtonsoft.Json.Formatting.None))) + "\n");
                case "xlsx": return WriteXlsx(columns, rows);
                default: throw new ToolFailure("Format “" + format + "” is not supported. Available: " + string.Join(", ", WriteFormats) + ".");
            }
        }

        private static JObject RowObject(string[] columns, object[] row)
        {
            var o = new JObject();
            for (var i = 0; i < columns.Length; i++)
                o[columns[i]] = row[i] == null ? JValue.CreateNull() : JToken.FromObject(row[i]);
            return o;
        }

        private static byte[] WriteCsv(string[] columns, IList<object[]> rows, string delimiter)
        {
            var sb = new StringBuilder();
            sb.Append(string.Join(delimiter, columns.Select(c => Quote(c, delimiter)))).Append("\r\n");
            foreach (var row in rows)
                sb.Append(string.Join(delimiter, row.Select(v => Quote(Cells.Text(v), delimiter)))).Append("\r\n");
            return Utf8Bom.GetPreamble().Concat(Utf8.GetBytes(sb.ToString())).ToArray();
        }

        private static string Quote(string text, string delimiter)
        {
            // A cell that Excel reads as a formula gets an apostrophe: otherwise data from the application could run for whoever opens the file.
            if (text.Length > 0 && (text[0] == '=' || text[0] == '+' || text[0] == '@' || (text[0] == '-' && !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out _))))
                text = "'" + text;
            return text.IndexOfAny(new[] { '"', '\r', '\n' }) >= 0 || text.Contains(delimiter) ? "\"" + text.Replace("\"", "\"\"") + "\"" : text;
        }

        private static byte[] WriteXlsx(string[] columns, IList<object[]> rows)
        {
            XNamespace main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            var sheetData = new XElement(main + "sheetData");
            sheetData.Add(RowElement(main, 1, columns.Cast<object>().ToArray(), bold: false));
            var number = 2;
            foreach (var row in rows)
                sheetData.Add(RowElement(main, number++, row, bold: false));
            var sheet = new XDocument(new XElement(main + "worksheet", sheetData));

            using (var memory = new MemoryStream())
            {
                using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true))
                {
                    AddEntry(zip, "[Content_Types].xml", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/><Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/><Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/></Types>");
                    AddEntry(zip, "_rels/.rels", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>");
                    AddEntry(zip, "xl/workbook.xml", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"Data\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>");
                    AddEntry(zip, "xl/_rels/workbook.xml.rels", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/></Relationships>");
                    AddEntry(zip, "xl/worksheets/sheet1.xml", "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" + sheet.Root.ToString(SaveOptions.DisableFormatting));
                }
                return memory.ToArray();
            }
        }

        private static XElement RowElement(XNamespace ns, int rowNumber, object[] values, bool bold)
        {
            var row = new XElement(ns + "row", new XAttribute("r", rowNumber));
            for (var i = 0; i < values.Length; i++)
            {
                var reference = ColumnName(i) + rowNumber;
                var value = values[i];
                if (value == null)
                    continue;
                if (value is long || value is double || value is int)
                    row.Add(new XElement(ns + "c", new XAttribute("r", reference), new XElement(ns + "v", Convert.ToString(value, CultureInfo.InvariantCulture))));
                else if (value is bool b)
                    row.Add(new XElement(ns + "c", new XAttribute("r", reference), new XAttribute("t", "b"), new XElement(ns + "v", b ? "1" : "0")));
                else
                    row.Add(new XElement(ns + "c", new XAttribute("r", reference), new XAttribute("t", "inlineStr"),
                        new XElement(ns + "is", new XElement(ns + "t", new XAttribute(XNamespace.Xml + "space", "preserve"), CleanXml(Cells.Text(value))))));
            }
            return row;
        }

        private static string CleanXml(string text) => new string(text.Where(c => c == '\t' || c == '\n' || c == '\r' || (c >= 0x20 && c != 0xFFFE && c != 0xFFFF)).ToArray());

        private static string ColumnName(int index)
        {
            var name = "";
            for (var n = index; n >= 0; n = n / 26 - 1)
                name = (char)('A' + n % 26) + name;
            return name;
        }

        private static int ColumnIndex(string reference)
        {
            var index = 0;
            foreach (var c in reference.TakeWhile(char.IsLetter))
                index = index * 26 + (char.ToUpperInvariant(c) - 'A' + 1);
            return index - 1;
        }

        private static void AddEntry(ZipArchive zip, string name, string content)
        {
            var entry = zip.CreateEntry(name, CompressionLevel.Fastest);
            using (var stream = entry.Open())
            {
                var bytes = Utf8.GetBytes(content);
                stream.Write(bytes, 0, bytes.Length);
            }
        }

        // ---- reading ----

        public sealed class Loaded
        {
            public string[] Columns;
            public List<object[]> Rows;
        }

        public static Loaded Read(byte[] bytes, string format, string delimiter, int maxRows)
        {
            switch (format)
            {
                case "csv": return ReadCsv(Decode(bytes), delimiter, maxRows);
                case "json": return ReadJson(Decode(bytes), maxRows);
                case "jsonl": return ReadJsonLines(Decode(bytes), maxRows);
                case "xlsx": return ReadXlsx(bytes, maxRows);
                default: throw new ToolFailure("Format “" + format + "” is not supported. Available: " + string.Join(", ", ReadFormats) + ".");
            }
        }

        private static string Decode(byte[] bytes)
        {
            try
            {
                return new UTF8Encoding(false, true).GetString(bytes).TrimStart('﻿');
            }
            catch (ArgumentException)
            {
                try
                {
                    return Encoding.GetEncoding(1251).GetString(bytes);
                }
                catch (ArgumentException)
                {
                    return Encoding.UTF8.GetString(bytes);
                }
            }
        }

        private static Loaded ReadCsv(string text, string delimiter, int maxRows)
        {
            var separator = string.IsNullOrEmpty(delimiter) ? Detect(text) : delimiter == "\\t" ? '\t' : delimiter[0];
            var records = ParseCsv(text, separator, maxRows + 1);
            if (records.Count == 0)
                throw new ToolFailure("The file is empty.");
            var header = records[0].Select((h, i) => string.IsNullOrWhiteSpace(h) ? "col" + (i + 1) : h.Trim()).ToArray();
            header = Unique(header);
            var rows = new List<object[]>();
            foreach (var record in records.Skip(1))
            {
                if (record.All(string.IsNullOrEmpty))
                    continue;
                var row = new object[header.Length];
                for (var i = 0; i < header.Length && i < record.Count; i++)
                    row[i] = record[i];
                rows.Add(row);
            }
            return new Loaded { Columns = header, Rows = rows };
        }

        private static char Detect(string text)
        {
            var first = text.Split('\n').FirstOrDefault() ?? "";
            var candidates = new[] { ';', '\t', ',' };
            return candidates.OrderByDescending(c => first.Count(x => x == c)).First();
        }

        private static List<List<string>> ParseCsv(string text, char separator, int maxRecords)
        {
            var records = new List<List<string>>();
            var record = new List<string>();
            var field = new StringBuilder();
            var quoted = false;
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (quoted)
                {
                    if (c == '"')
                    {
                        if (i + 1 < text.Length && text[i + 1] == '"')
                        {
                            field.Append('"');
                            i++;
                        }
                        else
                            quoted = false;
                    }
                    else
                        field.Append(c);
                }
                else if (c == '"' && field.Length == 0)
                    quoted = true;
                else if (c == separator)
                {
                    record.Add(field.ToString());
                    field.Clear();
                }
                else if (c == '\r' || c == '\n')
                {
                    if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                        i++;
                    record.Add(field.ToString());
                    field.Clear();
                    records.Add(record);
                    record = new List<string>();
                    if (records.Count >= maxRecords)
                        return records;
                }
                else
                    field.Append(c);
            }
            if (field.Length > 0 || record.Count > 0)
            {
                record.Add(field.ToString());
                records.Add(record);
            }
            return records;
        }

        private static string[] Unique(string[] names)
        {
            var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            return names.Select(n =>
            {
                if (!seen.TryGetValue(n, out var count))
                {
                    seen[n] = 1;
                    return n;
                }
                seen[n] = count + 1;
                return n + "_" + (count + 1);
            }).ToArray();
        }

        private static Loaded ReadJson(string text, int maxRows)
        {
            JToken token;
            try
            {
                token = JsonRpc.Parse(text); // dates stay as written, like the values the model compares them with
            }
            catch (Newtonsoft.Json.JsonException ex)
            {
                throw new ToolFailure("Invalid JSON: " + ex.Message);
            }
            if (token is JObject o && o["rows"] is JArray && o["columns"] is JArray columnsArray)
            {
                var columns = columnsArray.Select(t => (string)t).ToArray();
                var rows = ((JArray)o["rows"]).Take(maxRows).Select(r => r is JArray a ? columns.Select((c, i) => i < a.Count ? Cells.FromToken(a[i]) : null).ToArray() : new object[columns.Length]).ToList();
                return new Loaded { Columns = columns, Rows = rows };
            }
            if (token is JArray array)
                return FromObjects(array.OfType<JObject>().Take(maxRows).ToList());
            throw new ToolFailure("Expected an array of objects [{...},{...}] or {\"columns\":[...],\"rows\":[[...]]}.");
        }

        private static Loaded ReadJsonLines(string text, int maxRows)
        {
            var objects = new List<JObject>();
            foreach (var line in text.Split('\n').Where(l => !string.IsNullOrWhiteSpace(l)).Take(maxRows))
            {
                try
                {
                    objects.Add(JsonRpc.ParseObject(line));
                }
                catch (Newtonsoft.Json.JsonException ex)
                {
                    throw new ToolFailure("Invalid JSON Lines row: " + ex.Message);
                }
            }
            return FromObjects(objects);
        }

        private static Loaded FromObjects(List<JObject> objects)
        {
            var columns = objects.SelectMany(o => o.Properties().Select(p => p.Name)).Distinct(StringComparer.Ordinal).ToArray();
            if (columns.Length == 0)
                throw new ToolFailure("The file has no objects with fields.");
            return new Loaded { Columns = columns, Rows = objects.Select(o => columns.Select(c => Cells.FromToken(o[c])).ToArray()).ToList() };
        }

        private static Loaded ReadXlsx(byte[] bytes, int maxRows)
        {
            try
            {
                using (var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read))
                {
                    var shared = new List<string>();
                    var sharedEntry = zip.GetEntry("xl/sharedStrings.xml");
                    if (sharedEntry != null)
                    {
                        using (var stream = sharedEntry.Open())
                        {
                            var doc = XDocument.Load(stream);
                            shared = doc.Descendants().Where(e => e.Name.LocalName == "si").Select(si => string.Concat(si.Descendants().Where(e => e.Name.LocalName == "t").Select(t => t.Value))).ToList();
                        }
                    }
                    var sheetEntry = zip.GetEntry("xl/worksheets/sheet1.xml") ?? zip.Entries.FirstOrDefault(e => e.FullName.StartsWith("xl/worksheets/", StringComparison.Ordinal) && e.FullName.EndsWith(".xml", StringComparison.Ordinal));
                    if (sheetEntry == null)
                        throw new ToolFailure("The XLSX file has no sheet.");
                    var records = new List<List<string>>();
                    using (var stream = sheetEntry.Open())
                    {
                        foreach (var row in XDocument.Load(stream).Descendants().Where(e => e.Name.LocalName == "row"))
                        {
                            var cells = new List<string>();
                            foreach (var cell in row.Elements().Where(e => e.Name.LocalName == "c"))
                            {
                                var reference = (string)cell.Attribute("r");
                                var index = reference == null ? cells.Count : ColumnIndex(reference);
                                while (cells.Count < index)
                                    cells.Add("");
                                var type = (string)cell.Attribute("t");
                                var v = cell.Elements().FirstOrDefault(e => e.Name.LocalName == "v")?.Value;
                                string value;
                                if (type == "s")
                                    value = v != null && int.TryParse(v, out var si) && si < shared.Count ? shared[si] : "";
                                else if (type == "inlineStr")
                                    value = string.Concat(cell.Descendants().Where(e => e.Name.LocalName == "t").Select(t => t.Value));
                                else if (type == "b")
                                    value = v == "1" ? "true" : "false";
                                else
                                    value = v ?? "";
                                cells.Add(value);
                            }
                            records.Add(cells);
                            if (records.Count > maxRows)
                                break;
                        }
                    }
                    if (records.Count == 0)
                        throw new ToolFailure("The sheet is empty.");
                    var header = Unique(records[0].Select((h, i) => string.IsNullOrWhiteSpace(h) ? "col" + (i + 1) : h.Trim()).ToArray());
                    var rows = records.Skip(1).Where(r => r.Any(c => c.Length > 0)).Select(r => header.Select((h, i) => i < r.Count ? (object)r[i] : null).ToArray()).ToList();
                    return new Loaded { Columns = header, Rows = rows };
                }
            }
            catch (InvalidDataException)
            {
                throw new ToolFailure("The file does not look like an XLSX.");
            }
        }
    }
}
