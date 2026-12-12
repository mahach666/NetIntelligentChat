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
    /// Инструменты наборов результатов: просмотр, преобразование (фильтр, сортировка, группировка, вычисляемые колонки, объединение),
    /// загрузка из файла и выгрузка в файл. Набор лежит в памяти беседы, в контекст модели попадают только страницы.
    /// Файловые инструменты работают в папках, которые разрешил пользователь (выгрузка только с правом записи и после карточки).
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
                    "Наборы результатов. Без set: список наборов беседы. С set: страница строк (offset, limit до 200, columns).",
                    Schema(new JObject
                    {
                        ["set"] = Str("Id набора (s1, s2…)"),
                        ["offset"] = Num("С какой строки, по умолчанию 0"),
                        ["limit"] = Num("Сколько строк, по умолчанию 30"),
                        ["columns"] = new JObject { ["type"] = "array", ["items"] = new JObject { ["type"] = "string" }, ["description"] = "Какие колонки показать" },
                    }),
                    (args, ct) => Task.FromResult<object>(View(store, args)),
                    args => Loc.F("Набор: просмотр {0}", (string)args["set"] ?? Loc.T("списка")))
                .Read("set_transform",
                    "Преобразует набор цепочкой шагов и сохраняет результат новым набором (исходный не меняется). Шаг — объект с одним действием: " +
                    "where/whereAny [{column,op,value}] (op: eq ne contains notContains startsWith endsWith regex in gt ge lt le empty notEmpty); " +
                    "select [колонки]; rename {старое:новое}; sort [\"-колонка\"]; limit N; skip N; distinct [колонки]; " +
                    "group {by:[колонки], aggs:[{op:count|countDistinct|sum|avg|min|max|first|list, column, as}]}; " +
                    "derive {as, from, op:lower|upper|trim|length|date|month|year|replace|regex|concat, arg, arg2}; " +
                    "union \"s2\"; except|intersect {set:\"s2\", on:\"id\"}; join {set:\"s2\", on, select, prefix}.",
                    Schema(new JObject
                    {
                        ["set"] = Str("Id исходного набора"),
                        ["steps"] = new JObject { ["type"] = "array", ["items"] = new JObject { ["type"] = "object" }, ["description"] = "Шаги по порядку" },
                        ["title"] = Str("Название результата, необязательно"),
                    }, "set", "steps"),
                    (args, ct) => Task.FromResult<object>(Transform(store, args)),
                    args => Loc.F("Набор: преобразование {0}", (string)args["set"]))
                .Read("set_drop", "Удаляет набор из памяти беседы (set) или все наборы (all=true).",
                    Schema(new JObject { ["set"] = Str("Id набора"), ["all"] = Flag("Удалить все наборы") }),
                    (args, ct) => Task.FromResult<object>(Drop(store, args)));

            if (files != null && files.HasFolders)
            {
                tools.Read("set_load",
                    "Загружает таблицу из файла (csv, json, jsonl, xlsx) в новый набор. Файл должен лежать в разрешённой папке. Первая строка — названия колонок.",
                    Schema(new JObject
                    {
                        ["path"] = Str("Путь к файлу"),
                        ["format"] = Str("csv | json | jsonl | xlsx, по умолчанию по расширению"),
                        ["delimiter"] = Str("Разделитель csv, по умолчанию определяется сам"),
                        ["title"] = Str("Название набора"),
                    }, "path"),
                    (args, ct) => Task.FromResult<object>(Load(store, files, args)),
                    args => Loc.F("Набор: загрузка {0}", (string)args["path"]));

                if (files.Grants.Any(g => g.Write))
                {
                    tools.Write("set_export",
                        "Записывает набор в файл (csv с UTF-8 BOM и разделителем «;» для Excel, json, jsonl, xlsx) в папку с правом записи. Перед записью пользователь подтверждает карточку.",
                        Schema(new JObject
                        {
                            ["set"] = Str("Id набора"),
                            ["path"] = Str("Путь к файлу"),
                            ["format"] = Str("csv | json | jsonl | xlsx, по умолчанию по расширению"),
                            ["delimiter"] = Str("Разделитель csv, по умолчанию «;»"),
                            ["columns"] = new JObject { ["type"] = "array", ["items"] = new JObject { ["type"] = "string" }, ["description"] = "Какие колонки выгрузить" },
                            ["overwrite"] = Flag("Заменить существующий файл"),
                        }, "set", "path"),
                        args => ExportRequest(store, files, args, out _),
                        (args, ct) => Task.FromResult<object>(Export(store, files, args)),
                        args => Loc.F("Набор: выгрузка в {0}", (string)args["path"]));
                }
            }
            return tools;
        }

        // ---- просмотр ----

        private static object View(DataSetStore store, JObject args)
        {
            var id = Optional(args, "set");
            if (string.IsNullOrWhiteSpace(id))
            {
                var list = store.List();
                return new
                {
                    sets = list.Select(s => new { set = s.Id, title = s.Title, rows = s.Rows.Count, columns = s.Columns }),
                    note = list.Count == 0 ? "Наборов пока нет: их создают поиск, обход дерева и set_load." : null,
                };
            }
            var set = store.Get(id);
            var offset = Int(args, "offset", 0, 0, int.MaxValue);
            var limit = Int(args, "limit", 30, 1, MaxViewRows);
            var columns = (args["columns"] as JArray)?.Select(t => (string)t).ToArray();
            var page = set.Rows.Skip(offset).Take(limit).ToList();
            var result = DataSetPublisher.Page(set.Id, set.Columns, page, offset, set.Rows.Count, columns);
            if (offset + page.Count < set.Rows.Count)
                result["next"] = offset + page.Count;
            return result;
        }

        // ---- преобразование ----

        private static object Transform(DataSetStore store, JObject args)
        {
            var source = store.Get(Required(args, "set"));
            var table = DataSetOps.Run(source, args["steps"] as JArray, store.Get);
            if (table.Columns.Length == 0)
                throw new ToolFailure("Результат без колонок.");
            var result = store.Add(table.Columns, table.Rows, Optional(args, "title") ?? "из " + source.Id, out var truncated);
            var page = DataSetPublisher.Page(result.Id, result.Columns, result.Rows.Take(DataSetPublisher.DefaultPreviewRows).ToList(), 0, result.Rows.Count);
            page["from"] = source.Id;
            var notes = new List<string>();
            if (result.Rows.Count > DataSetPublisher.DefaultPreviewRows)
                notes.Add("Показаны первые " + DataSetPublisher.DefaultPreviewRows + ", остальное: set_view " + result.Id);
            if (truncated)
                notes.Add("Результат обрезан до " + DataSetStore.MaxRowsPerSet + " строк");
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
            return store.Drop(id) ? (object)new { dropped = 1, set = id } : throw new ToolFailure("Набор «" + id + "» не найден.");
        }

        // ---- файлы ----

        private static object Load(DataSetStore store, FolderPolicy files, JObject args)
        {
            var path = files.Authorize(Required(args, "path"), write: false);
            if (!File.Exists(path))
                throw new ToolFailure("Файл не найден: " + path);
            var info = new FileInfo(path);
            if (info.Length > MaxLoadBytes)
                throw new ToolFailure("Файл больше " + MaxLoadBytes / (1024 * 1024) + " МБ: разбей его на части.");
            var format = DataFormats.FormatFromPath(path, Optional(args, "format"));
            DataFormats.Loaded loaded;
            try
            {
                loaded = DataFormats.Read(File.ReadAllBytes(path), format, Optional(args, "delimiter"), DataSetStore.MaxRowsPerSet);
            }
            catch (IOException ex)
            {
                throw new ToolFailure("Не удалось прочитать файл: " + ex.Message);
            }
            var set = store.Add(loaded.Columns, loaded.Rows, Optional(args, "title") ?? Path.GetFileName(path), out var truncated);
            var page = DataSetPublisher.Page(set.Id, set.Columns, set.Rows.Take(DataSetPublisher.DefaultPreviewRows).ToList(), 0, set.Rows.Count);
            var notes = new List<string>();
            if (set.Rows.Count > DataSetPublisher.DefaultPreviewRows)
                notes.Add("Показаны первые " + DataSetPublisher.DefaultPreviewRows + ", остальное: set_view " + set.Id);
            if (truncated)
                notes.Add("Файл прочитан не целиком: лимит " + DataSetStore.MaxRowsPerSet + " строк");
            if (notes.Count > 0)
                page["note"] = string.Join(". ", notes) + ".";
            return page;
        }

        private static ConfirmationRequest ExportRequest(DataSetStore store, FolderPolicy files, JObject args, out string path)
        {
            var set = store.Get(Required(args, "set"));
            path = files.Authorize(Required(args, "path"), write: true);
            if (Directory.Exists(path))
                throw new ToolFailure("Это папка: " + path);
            var format = DataFormats.FormatFromPath(path, Optional(args, "format"));
            if (!DataFormats.WriteFormats.Contains(format))
                throw new ToolFailure("Формат «" + format + "» не поддержан. Есть: " + string.Join(", ", DataFormats.WriteFormats) + ".");
            var exists = File.Exists(path);
            if (exists && !Bool(args, "overwrite"))
                throw new ToolFailure("Файл уже существует: " + path + ". Чтобы заменить его, передай overwrite=true или выбери другое имя.");
            var columns = (args["columns"] as JArray)?.Select(t => (string)t).ToArray();
            return new ConfirmationRequest
            {
                Title = Loc.T("Записать таблицу в файл"),
                Lines = new[]
                {
                    Loc.F("Файл: {0}", path),
                    exists ? Loc.F("Перезапись существующего файла ({0} байт).", new FileInfo(path).Length) : Loc.T("Новый файл."),
                    Loc.F("Формат: {0}, строк: {1}, колонок: {2}.", format, set.Rows.Count, columns?.Length ?? set.Columns.Length),
                    Loc.F("Колонки: {0}", string.Join(", ", columns ?? set.Columns)),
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
                throw new ToolFailure("Не удалось записать файл: " + ex.Message);
            }
            return new { written = true, path, rows = rows.Count, bytes = bytes.Length, format };
        }
    }
}
