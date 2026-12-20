using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Host;
using NetIntelligentChat.Core.Tools;
using static NetIntelligentChat.Core.Tools.ToolArgs;
using NetIntelligentChat.Core.Localization;

namespace NetIntelligentChat.Core.Data
{
    /// <summary>
    /// Result set tools: viewing, transformation (filter, sort, group, computed columns, combining),
    /// loading from a file and exporting to a file. A set lives in the conversation's memory; only pages go into the model's context.
    /// The file tools work in the folders the user allowed (export only with write permission and after a card).
    /// </summary>
    public static class DataSetTools
    {
        private const int MaxViewRows = 200;
        private const int MaxLoadBytes = 20 * 1024 * 1024;
        private static readonly TimeSpan ConfirmTimeout = TimeSpan.FromMinutes(2);

        public static ToolSet Create(DataSetStore store, FolderPolicy files, WriteModeSwitch mode, IConfirmationService confirmations, Action<string, object> log)
        {
            var tools = new ToolSet(mode, confirmations, log)
                .Read("set_view",
                    "Result sets. Without set: the list of the conversation's sets. With set: a page of rows (offset, limit up to 200, columns).",
                    Schema(new JObject
                    {
                        ["set"] = Str("Set id (s1, s2…)"),
                        ["offset"] = Num("From which row, 0 by default"),
                        ["limit"] = Num("How many rows, 30 by default"),
                        ["columns"] = new JObject { ["type"] = "array", ["items"] = new JObject { ["type"] = "string" }, ["description"] = "Which columns to show" },
                    }),
                    (args, ct) => Task.FromResult<object>(View(store, args)),
                    args => Loc.F("Set: view {0}", (string)args["set"] ?? Loc.T("the list")))
                .Read("set_transform",
                    "Transforms a set with a chain of steps and saves the result as a new set (the source does not change). A step is an object with a single action: " +
                    "where/whereAny [{column,op,value}] (op: eq ne contains notContains startsWith endsWith regex in gt ge lt le empty notEmpty); " +
                    "select [columns]; rename {old:new}; sort [\"-column\"]; limit N; skip N; distinct [columns]; " +
                    "group {by:[columns], aggs:[{op:count|countDistinct|sum|avg|min|max|first|list, column, as}]}; " +
                    "derive {as, from, op:lower|upper|trim|length|date|month|year|replace|regex|concat, arg, arg2}; " +
                    "union \"s2\"; except|intersect {set:\"s2\", on:\"id\"}; join {set:\"s2\", on, select, prefix}.",
                    Schema(new JObject
                    {
                        ["set"] = Str("Id of the source set"),
                        ["steps"] = new JObject { ["type"] = "array", ["items"] = new JObject { ["type"] = "object" }, ["description"] = "Steps in order" },
                        ["title"] = Str("Title of the result, optional"),
                    }, "set", "steps"),
                    (args, ct) => Task.FromResult<object>(Transform(store, args)),
                    args => Loc.F("Set: transform {0}", (string)args["set"]))
                .Read("set_drop", "Removes a set from the conversation's memory (set) or all sets (all=true).",
                    Schema(new JObject { ["set"] = Str("Set id"), ["all"] = Flag("Remove all sets") }),
                    (args, ct) => Task.FromResult<object>(Drop(store, args)));

            if (files != null && files.IsUsable)
            {
                tools.Read("set_load",
                    "Loads a table from a file (csv, json, jsonl, xlsx) into a new set. The file must be in an allowed folder. The first row holds the column names.",
                    Schema(new JObject
                    {
                        ["path"] = Str("Path to the file"),
                        ["format"] = Str("csv | json | jsonl | xlsx, by extension by default"),
                        ["delimiter"] = Str("csv delimiter, detected automatically by default"),
                        ["title"] = Str("Title of the set"),
                    }, "path"),
                    (args, ct) => LoadAsync(store, files, args, ct),
                    args => Loc.F("Set: load {0}", (string)args["path"]));

                if (files.Grants.Any(g => g.Write))
                {
                    tools.Write("set_export",
                        "Writes a set to a file (csv with a UTF-8 BOM and the \";\" delimiter for Excel, json, jsonl, xlsx) in a folder with write permission. The user confirms a card before writing.",
                        Schema(new JObject
                        {
                            ["set"] = Str("Set id"),
                            ["path"] = Str("Path to the file"),
                            ["format"] = Str("csv | json | jsonl | xlsx, by extension by default"),
                            ["delimiter"] = Str("csv delimiter, \";\" by default"),
                            ["columns"] = new JObject { ["type"] = "array", ["items"] = new JObject { ["type"] = "string" }, ["description"] = "Which columns to export" },
                            ["overwrite"] = Flag("Replace an existing file"),
                        }, "set", "path"),
                        args => ExportRequest(store, files, args, out _),
                        (args, ct) => Task.FromResult<object>(Export(store, files, args)),
                        args => Loc.F("Set: export to {0}", (string)args["path"]));
                }
            }
            return tools;
        }

        // ---- viewing ----

        private static object View(DataSetStore store, JObject args)
        {
            var id = Optional(args, "set");
            if (string.IsNullOrWhiteSpace(id))
            {
                var list = store.List();
                return new
                {
                    sets = list.Select(s => new { set = s.Id, title = s.Title, rows = s.RowCount, columns = s.Columns }),
                    note = list.Count == 0 ? "There are no sets yet: they are created by search, tree traversal and set_load." : null,
                };
            }
            var set = store.Get(id);
            var offset = Int(args, "offset", 0, 0, int.MaxValue);
            var limit = Int(args, "limit", 30, 1, MaxViewRows);
            var columns = (args["columns"] as JArray)?.Select(t => (string)t).ToArray();
            if (columns?.Length == 0) columns = null;
            var selected = columns == null ? set.Columns : columns.Select(c => set.Columns[set.ColumnIndex(c)]).ToArray();
            var page = set.ReadPage(offset, limit, columns);
            var result = DataSetPublisher.Page(set.Id, selected, page, offset, set.RowCount);
            if (offset + page.Count < set.RowCount)
                result["next"] = offset + page.Count;
            return result;
        }

        // ---- transformation ----

        private static object Transform(DataSetStore store, JObject args)
        {
            var source = store.Get(Required(args, "set"));
            var table = DataSetOps.Run(source, args["steps"] as JArray, store.Get);
            if (table.Columns.Length == 0)
                throw new ToolFailure("The result has no columns.");
            var result = store.Add(table.Columns, table.Rows, Optional(args, "title") ?? "from " + source.Id, out var truncated);
            var page = DataSetPublisher.Page(result.Id, result.Columns, result.ReadPage(0, DataSetPublisher.DefaultPreviewRows), 0, result.RowCount);
            page["from"] = source.Id;
            var notes = new List<string>();
            if (result.RowCount > DataSetPublisher.DefaultPreviewRows)
                notes.Add("Showing the first " + DataSetPublisher.DefaultPreviewRows + ", the rest: set_view " + result.Id);
            if (truncated)
                notes.Add("The result is truncated to " + DataSetStore.MaxRowsPerSet + " rows");
            if (notes.Count > 0)
                page["note"] = string.Join(". ", notes) + ".";
            return page;
        }

        private static object Drop(DataSetStore store, JObject args)
        {
            if (Bool(args, "all"))
            {
                var count = store.List().Count;
                store.Clear();
                return new { dropped = count };
            }
            var id = Required(args, "set");
            return store.Drop(id) ? (object)new { dropped = 1, set = id } : throw new ToolFailure("Set “" + id + "” not found.");
        }

        // ---- files ----

        private static async Task<object> LoadAsync(DataSetStore store, FolderPolicy files, JObject args, CancellationToken cancellation)
        {
            var path = await files.AuthorizeAsync(Required(args, "path"), write: false, cancellation).ConfigureAwait(false);
            if (!File.Exists(path))
                throw new ToolFailure("File not found: " + path);
            var info = new FileInfo(path);
            if (info.Length > MaxLoadBytes)
                throw new ToolFailure("The file is larger than " + MaxLoadBytes / (1024 * 1024) + " MB: split it into parts.");
            var format = DataFormats.FormatFromPath(path, Optional(args, "format"));
            DataFormats.Loaded loaded;
            try
            {
                loaded = DataFormats.Read(File.ReadAllBytes(path), format, Optional(args, "delimiter"), DataSetStore.MaxRowsPerSet);
            }
            catch (IOException ex)
            {
                throw new ToolFailure("Could not read the file: " + ex.Message);
            }
            var set = store.Add(loaded.Columns, loaded.Rows, Optional(args, "title") ?? Path.GetFileName(path), out var truncated);
            var page = DataSetPublisher.Page(set.Id, set.Columns, set.ReadPage(0, DataSetPublisher.DefaultPreviewRows), 0, set.RowCount);
            var notes = new List<string>();
            if (set.RowCount > DataSetPublisher.DefaultPreviewRows)
                notes.Add("Showing the first " + DataSetPublisher.DefaultPreviewRows + ", the rest: set_view " + set.Id);
            if (truncated)
                notes.Add("The file was not read in full: the limit is " + DataSetStore.MaxRowsPerSet + " rows");
            if (notes.Count > 0)
                page["note"] = string.Join(". ", notes) + ".";
            return page;
        }

        private static ConfirmationRequest ExportRequest(DataSetStore store, FolderPolicy files, JObject args, out string path)
        {
            var set = store.Get(Required(args, "set"));
            path = files.Authorize(Required(args, "path"), write: true);
            if (Directory.Exists(path))
                throw new ToolFailure("This is a folder: " + path);
            var format = DataFormats.FormatFromPath(path, Optional(args, "format"));
            if (!DataFormats.WriteFormats.Contains(format))
                throw new ToolFailure("Format “" + format + "” is not supported. Available: " + string.Join(", ", DataFormats.WriteFormats) + ".");
            var exists = File.Exists(path);
            if (exists && !Bool(args, "overwrite"))
                throw new ToolFailure("The file already exists: " + path + ". To replace it, pass overwrite=true or choose another name.");
            var columns = (args["columns"] as JArray)?.Select(t => (string)t).ToArray();
            return new ConfirmationRequest
            {
                Title = Loc.T("Write the table to a file"),
                Lines = new[]
                {
                    Loc.F("File: {0}", path),
                    exists ? Loc.F("Overwriting an existing file ({0} bytes).", new FileInfo(path).Length) : Loc.T("New file."),
                    Loc.F("Format: {0}, rows: {1}, columns: {2}.", format, set.RowCount, columns?.Length ?? set.Columns.Length),
                    Loc.F("Columns: {0}", string.Join(", ", columns ?? set.Columns)),
                },
            };
        }

        private static object Export(DataSetStore store, FolderPolicy files, JObject args)
        {
            ExportRequest(store, files, args, out var path);
            var set = store.Get(Required(args, "set"));
            var columns = set.Columns;
            var rows = (IList<object[]>)set.Rows;
            var picked = (args["columns"] as JArray)?.Select(t => (string)t).ToArray();
            if (picked != null && picked.Length > 0)
            {
                var indexes = picked.Select(set.ColumnIndex).ToArray();
                columns = indexes.Select(i => set.Columns[i]).ToArray();
                rows = set.Rows.Select(r => indexes.Select(i => r[i]).ToArray()).ToList();
            }
            var format = DataFormats.FormatFromPath(path, Optional(args, "format"));
            var bytes = DataFormats.Write(columns, rows, format, Optional(args, "delimiter"));
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllBytes(path, bytes);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                throw new ToolFailure("Could not write the file: " + ex.Message);
            }
            return new { written = true, path, rows = rows.Count, bytes = bytes.Length, format };
        }
    }
}
