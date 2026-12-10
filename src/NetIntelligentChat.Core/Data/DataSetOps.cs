using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using NetIntelligentChat.Core.Tools;

namespace NetIntelligentChat.Core.Data
{
    /// <summary>Цепочка преобразований набора: фильтр, колонки, сортировка, группировка, вычисляемые колонки, объединение наборов.</summary>
    public static class DataSetOps
    {
        private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(2);

        public sealed class Table
        {
            public string[] Columns;
            public List<object[]> Rows;

            public int Index(string name, string setHint = null)
            {
                var i = Array.FindIndex(Columns, c => string.Equals(c, name, StringComparison.OrdinalIgnoreCase));
                if (i < 0)
                    throw new ToolFailure("Нет колонки «" + name + "»" + (setHint != null ? " в " + setHint : " на этом шаге") + ". Есть: " + string.Join(", ", Columns) + ".");
                return i;
            }
        }

        /// <summary>Выполняет шаги по порядку над копией набора. Исходный набор не меняется.</summary>
        public static Table Run(DataSet source, JArray steps, Func<string, DataSet> lookup)
        {
            if (steps == null || steps.Count == 0)
                throw new ToolFailure("Не указаны шаги (steps): например [{\"where\":[{\"column\":\"type\",\"op\":\"eq\",\"value\":\"Project\"}]},{\"sort\":[\"-modified\"]},{\"limit\":50}].");
            var table = new Table { Columns = source.Columns.ToArray(), Rows = source.Rows.ToList() };
            var number = 0;
            foreach (var token in steps)
            {
                number++;
                if (!(token is JObject step) || step.Properties().Count() != 1)
                    throw new ToolFailure("Шаг " + number + ": ожидается объект с одним действием (where, whereAny, select, rename, sort, limit, skip, distinct, group, derive, union, except, intersect, join).");
                var property = step.Properties().First();
                try
                {
                    Apply(table, property.Name, property.Value, lookup);
                }
                catch (ToolFailure ex)
                {
                    throw new ToolFailure("Шаг " + number + " (" + property.Name + "): " + ex.Message);
                }
                catch (RegexMatchTimeoutException)
                {
                    throw new ToolFailure("Шаг " + number + " (" + property.Name + "): регулярное выражение выполнялось слишком долго.");
                }
            }
            return table;
        }

        private static void Apply(Table table, string op, JToken arg, Func<string, DataSet> lookup)
        {
            switch (op)
            {
                case "where":
                    Filter(table, Conditions(arg), all: true);
                    break;
                case "whereAny":
                    Filter(table, Conditions(arg), all: false);
                    break;
                case "select":
                    Select(table, arg);
                    break;
                case "rename":
                    Rename(table, arg);
                    break;
                case "sort":
                    Sort(table, arg);
                    break;
                case "limit":
                    table.Rows = table.Rows.Take(Math.Max(0, (int)arg)).ToList();
                    break;
                case "skip":
                    table.Rows = table.Rows.Skip(Math.Max(0, (int)arg)).ToList();
                    break;
                case "distinct":
                    Distinct(table, arg);
                    break;
                case "group":
                    Group(table, arg as JObject ?? throw new ToolFailure("Ожидается {\"by\":[...],\"aggs\":[...]}."));
                    break;
                case "derive":
                    Derive(table, arg as JObject ?? throw new ToolFailure("Ожидается {\"as\":\"имя\",\"from\":\"колонка\",\"op\":\"lower|upper|trim|regex|replace|length|concat|date|month|year\"}."));
                    break;
                case "union":
                    Union(table, lookup(Text(arg)));
                    break;
                case "except":
                    SetOp(table, arg, lookup, keepMatches: false);
                    break;
                case "intersect":
                    SetOp(table, arg, lookup, keepMatches: true);
                    break;
                case "join":
                    Join(table, arg as JObject ?? throw new ToolFailure("Ожидается {\"set\":\"s2\",\"on\":\"колонка\",\"select\":[...]}."), lookup);
                    break;
                default:
                    throw new ToolFailure("неизвестное действие. Доступны: where, whereAny, select, rename, sort, limit, skip, distinct, group, derive, union, except, intersect, join.");
            }
        }

        private static string Text(JToken token) => token.Type == JTokenType.String ? (string)token : throw new ToolFailure("Ожидается строка (id набора).");

        // ---- фильтр ----

        private sealed class Condition
        {
            public string Column;
            public string Op;
            public JToken Value;
        }

        private static List<Condition> Conditions(JToken arg)
        {
            var list = new List<Condition>();
            var items = arg is JArray array ? array.OfType<JObject>().ToList() : (arg is JObject single ? new List<JObject> { single } : null);
            if (items == null || items.Count == 0)
                throw new ToolFailure("Ожидается список условий [{\"column\":\"...\",\"op\":\"eq\",\"value\":...}].");
            foreach (var item in items)
            {
                var column = (string)item["column"];
                if (string.IsNullOrWhiteSpace(column))
                    throw new ToolFailure("В условии не указана column.");
                list.Add(new Condition { Column = column, Op = ((string)item["op"] ?? "eq").Trim(), Value = item["value"] });
            }
            return list;
        }

        private static void Filter(Table table, List<Condition> conditions, bool all)
        {
            var tests = conditions.Select(c => Predicate(c, table.Index(c.Column))).ToList();
            table.Rows = table.Rows.Where(row => all ? tests.All(t => t(row)) : tests.Any(t => t(row))).ToList();
        }

        private static Func<object[], bool> Predicate(Condition c, int index)
        {
            var wanted = c.Value == null || c.Value.Type == JTokenType.Null ? null : Cells.FromToken(c.Value);
            var wantedText = Cells.Text(wanted);
            switch (c.Op)
            {
                case "empty": return r => Cells.IsEmpty(r[index]);
                case "notEmpty": return r => !Cells.IsEmpty(r[index]);
                case "eq": return r => Equal(r[index], wanted);
                case "ne": return r => !Equal(r[index], wanted);
                case "contains": return r => Cells.Text(r[index]).IndexOf(wantedText, StringComparison.OrdinalIgnoreCase) >= 0;
                case "notContains": return r => Cells.Text(r[index]).IndexOf(wantedText, StringComparison.OrdinalIgnoreCase) < 0;
                case "startsWith": return r => Cells.Text(r[index]).StartsWith(wantedText, StringComparison.OrdinalIgnoreCase);
                case "endsWith": return r => Cells.Text(r[index]).EndsWith(wantedText, StringComparison.OrdinalIgnoreCase);
                case "regex":
                {
                    var regex = MakeRegex(wantedText);
                    return r => regex.IsMatch(Cells.Text(r[index]));
                }
                case "in":
                {
                    var values = (c.Value as JArray ?? throw new ToolFailure("Для in нужен массив value.")).Select(Cells.FromToken).ToList();
                    return r => values.Any(v => Equal(r[index], v));
                }
                case "gt": return r => !Cells.IsEmpty(r[index]) && Cells.Compare(r[index], wanted) > 0;
                case "ge": return r => !Cells.IsEmpty(r[index]) && Cells.Compare(r[index], wanted) >= 0;
                case "lt": return r => !Cells.IsEmpty(r[index]) && Cells.Compare(r[index], wanted) < 0;
                case "le": return r => !Cells.IsEmpty(r[index]) && Cells.Compare(r[index], wanted) <= 0;
                default:
                    throw new ToolFailure("неизвестная операция «" + c.Op + "». Есть: eq, ne, contains, notContains, startsWith, endsWith, regex, in, gt, ge, lt, le, empty, notEmpty.");
            }
        }

        private static bool Equal(object cell, object wanted)
        {
            if (Cells.IsEmpty(cell) || Cells.IsEmpty(wanted))
                return Cells.IsEmpty(cell) && Cells.IsEmpty(wanted);
            if (Cells.TryNumber(cell, out var a) && Cells.TryNumber(wanted, out var b))
                return a == b;
            return string.Equals(Cells.Text(cell), Cells.Text(wanted), StringComparison.OrdinalIgnoreCase);
        }

        private static Regex MakeRegex(string pattern)
        {
            try
            {
                return new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout);
            }
            catch (ArgumentException ex)
            {
                throw new ToolFailure("Некорректное регулярное выражение: " + ex.Message);
            }
        }

        // ---- колонки ----

        private static void Select(Table table, JToken arg)
        {
            var names = (arg as JArray)?.Select(t => (string)t).ToList() ?? throw new ToolFailure("Ожидается список колонок.");
            if (names.Count == 0)
                throw new ToolFailure("Список колонок пуст.");
            var indexes = names.Select(n => table.Index(n)).ToArray();
            table.Rows = table.Rows.Select(r => indexes.Select(i => r[i]).ToArray()).ToList();
            table.Columns = indexes.Select(i => table.Columns[i]).ToArray();
        }

        private static void Rename(Table table, JToken arg)
        {
            var map = arg as JObject ?? throw new ToolFailure("Ожидается {\"старое\":\"новое\"}.");
            var columns = table.Columns.ToArray();
            foreach (var pair in map.Properties())
                columns[table.Index(pair.Name)] = (string)pair.Value;
            if (columns.Distinct(StringComparer.OrdinalIgnoreCase).Count() != columns.Length)
                throw new ToolFailure("После переименования имена колонок повторяются.");
            table.Columns = columns;
        }

        private static void Sort(Table table, JToken arg)
        {
            var keys = new List<(int Index, bool Desc)>();
            foreach (var item in arg is JArray a ? a : new JArray(arg))
            {
                if (item is JObject o)
                    keys.Add((table.Index((string)o["column"]), (bool?)o["desc"] ?? false));
                else
                {
                    var text = (string)item ?? "";
                    var desc = text.StartsWith("-", StringComparison.Ordinal);
                    keys.Add((table.Index(text.TrimStart('-', '+')), desc));
                }
            }
            if (keys.Count == 0)
                throw new ToolFailure("Не указан порядок сортировки: [\"-modified\"] или [{\"column\":\"name\"}].");

            IOrderedEnumerable<object[]> ordered = null;
            foreach (var key in keys)
            {
                var comparer = Comparer<object>.Create(Cells.Compare);
                ordered = ordered == null
                    ? (key.Desc ? table.Rows.OrderByDescending(r => r[key.Index], comparer) : table.Rows.OrderBy(r => r[key.Index], comparer))
                    : (key.Desc ? ordered.ThenByDescending(r => r[key.Index], comparer) : ordered.ThenBy(r => r[key.Index], comparer));
            }
            table.Rows = ordered.ToList();
        }

        private static void Distinct(Table table, JToken arg)
        {
            var names = arg is JArray a ? a.Select(t => (string)t).ToList() : table.Columns.ToList();
            var indexes = names.Select(n => table.Index(n)).ToArray();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var rows = new List<object[]>();
            foreach (var row in table.Rows)
            {
                if (seen.Add(string.Join("\u001f", indexes.Select(i => Cells.Text(row[i])))))
                    rows.Add(indexes.Select(i => row[i]).ToArray());
            }
            table.Rows = rows;
            table.Columns = indexes.Select(i => table.Columns[i]).ToArray();
        }

        // ---- группировка ----

        private static void Group(Table table, JObject arg)
        {
            var by = (arg["by"] as JArray)?.Select(t => (string)t).ToList() ?? new List<string>();
            var byIndexes = by.Select(n => table.Index(n)).ToArray();
            var aggs = (arg["aggs"] as JArray)?.OfType<JObject>().ToList() ?? new List<JObject>();
            if (aggs.Count == 0)
                aggs.Add(new JObject { ["op"] = "count", ["as"] = "count" });

            var specs = aggs.Select(a =>
            {
                var op = ((string)a["op"] ?? "count").Trim();
                var column = (string)a["column"];
                var name = (string)a["as"] ?? (op == "count" || column == null ? op : op + "_" + column);
                if (op != "count" && column == null)
                    throw new ToolFailure("Для " + op + " нужна column.");
                return new { Op = op, Index = column == null ? -1 : table.Index(column), Name = name };
            }).ToList();

            var groups = new List<KeyValuePair<string, List<object[]>>>();
            var lookup = new Dictionary<string, List<object[]>>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in table.Rows)
            {
                var key = string.Join("\u001f", byIndexes.Select(i => Cells.Text(row[i])));
                if (!lookup.TryGetValue(key, out var list))
                {
                    list = new List<object[]>();
                    lookup[key] = list;
                    groups.Add(new KeyValuePair<string, List<object[]>>(key, list));
                }
                list.Add(row);
            }
            if (byIndexes.Length == 0 && groups.Count == 0)
                groups.Add(new KeyValuePair<string, List<object[]>>("", new List<object[]>()));

            var rows = new List<object[]>();
            foreach (var group in groups)
            {
                var first = group.Value.FirstOrDefault();
                var output = new List<object>();
                foreach (var i in byIndexes)
                    output.Add(first?[i]);
                foreach (var spec in specs)
                    output.Add(Aggregate(spec.Op, spec.Index, group.Value));
                rows.Add(output.ToArray());
            }
            table.Columns = by.Select((n, i) => table.Columns[byIndexes[i]]).Concat(specs.Select(s => s.Name)).ToArray();
            table.Rows = rows;
        }

        private static object Aggregate(string op, int index, List<object[]> rows)
        {
            switch (op)
            {
                case "count": return (long)rows.Count;
                case "countDistinct": return (long)rows.Select(r => Cells.Text(r[index])).Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Count();
                case "sum":
                case "avg":
                {
                    var numbers = Numbers(rows, index);
                    if (numbers.Count == 0)
                        return null;
                    var sum = numbers.Sum();
                    return op == "sum" ? Whole(sum) : Round(sum / numbers.Count);
                }
                case "min":
                case "max":
                {
                    var values = rows.Select(r => r[index]).Where(v => !Cells.IsEmpty(v)).ToList();
                    if (values.Count == 0)
                        return null;
                    return op == "min" ? values.Aggregate((a, b) => Cells.Compare(a, b) <= 0 ? a : b) : values.Aggregate((a, b) => Cells.Compare(a, b) >= 0 ? a : b);
                }
                case "first": return rows.Select(r => r[index]).FirstOrDefault(v => !Cells.IsEmpty(v));
                case "list":
                    return string.Join("; ", rows.Select(r => Cells.Text(r[index])).Where(t => t.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(20));
                default:
                    throw new ToolFailure("неизвестная агрегация «" + op + "». Есть: count, countDistinct, sum, avg, min, max, first, list.");
            }
        }

        private static List<double> Numbers(List<object[]> rows, int index)
        {
            var list = new List<double>();
            foreach (var row in rows)
            {
                if (Cells.TryNumber(row[index], out var n))
                    list.Add(n);
            }
            return list;
        }

        private static object Whole(double value) => Math.Abs(value - Math.Round(value)) < 1e-9 && Math.Abs(value) < long.MaxValue ? (object)(long)Math.Round(value) : Round(value);

        private static object Round(double value) => Math.Round(value, 4);

        // ---- вычисляемые колонки ----

        private static void Derive(Table table, JObject arg)
        {
            var name = (string)arg["as"];
            if (string.IsNullOrWhiteSpace(name))
                throw new ToolFailure("Не указано имя новой колонки (as).");
            if (table.Columns.Any(c => string.Equals(c, name, StringComparison.OrdinalIgnoreCase)))
                throw new ToolFailure("Колонка «" + name + "» уже есть.");
            var op = ((string)arg["op"] ?? "").Trim();
            var param = (string)arg["arg"] ?? "";
            var param2 = (string)arg["arg2"] ?? "";

            Func<object[], object> compute;
            if (op == "concat")
            {
                var parts = (arg["from"] is JArray array ? array.Select(t => (string)t) : new[] { (string)arg["from"] }).Select(n => table.Index(n)).ToArray();
                compute = r => string.Join(param, parts.Select(i => Cells.Text(r[i])));
            }
            else
            {
                var index = table.Index((string)arg["from"] ?? throw new ToolFailure("Не указана колонка-источник (from)."));
                switch (op)
                {
                    case "lower": compute = r => Cells.Text(r[index]).ToLowerInvariant(); break;
                    case "upper": compute = r => Cells.Text(r[index]).ToUpperInvariant(); break;
                    case "trim": compute = r => Cells.Text(r[index]).Trim(); break;
                    case "length": compute = r => (object)(long)Cells.Text(r[index]).Length; break;
                    case "date": compute = r => Cut(Cells.Text(r[index]), 10); break;
                    case "month": compute = r => Cut(Cells.Text(r[index]), 7); break;
                    case "year": compute = r => Cut(Cells.Text(r[index]), 4); break;
                    case "replace": compute = r => Cells.Text(r[index]).Replace(param, param2); break;
                    case "regex":
                    {
                        var regex = MakeRegex(param);
                        var group = arg["group"] != null ? (int)arg["group"] : (regex.GetGroupNumbers().Length > 1 ? 1 : 0);
                        compute = r =>
                        {
                            var match = regex.Match(Cells.Text(r[index]));
                            return match.Success ? match.Groups[group].Value : null;
                        };
                        break;
                    }
                    default:
                        throw new ToolFailure("неизвестная операция «" + op + "». Есть: lower, upper, trim, length, date, month, year, replace, regex, concat.");
                }
            }
            table.Rows = table.Rows.Select(r => r.Concat(new[] { compute(r) }).ToArray()).ToList();
            table.Columns = table.Columns.Concat(new[] { name }).ToArray();
        }

        private static string Cut(string text, int length) => text.Length > length ? text.Substring(0, length) : text;

        // ---- несколько наборов ----

        private static void Union(Table table, DataSet other)
        {
            var map = table.Columns.Select(c => other.TryColumnIndex(c)).ToArray();
            if (map.All(i => i < 0))
                throw new ToolFailure("У набора " + other.Id + " нет ни одной общей колонки. Есть: " + string.Join(", ", other.Columns) + ".");
            table.Rows = table.Rows.Concat(other.Rows.Select(r => map.Select(i => i < 0 ? null : r[i]).ToArray())).ToList();
        }

        private static void SetOp(Table table, JToken arg, Func<string, DataSet> lookup, bool keepMatches)
        {
            string setId;
            string column = "id";
            if (arg is JObject o)
            {
                setId = (string)o["set"];
                column = (string)o["on"] ?? "id";
            }
            else
                setId = (string)arg;
            var other = lookup(setId);
            var otherIndex = other.ColumnIndex(column);
            var index = table.Index(column);
            var keys = new HashSet<string>(other.Rows.Select(r => Cells.Text(r[otherIndex])), StringComparer.OrdinalIgnoreCase);
            table.Rows = table.Rows.Where(r => keys.Contains(Cells.Text(r[index])) == keepMatches).ToList();
        }

        private static void Join(Table table, JObject arg, Func<string, DataSet> lookup)
        {
            var other = lookup((string)arg["set"]);
            var onLeft = table.Index((string)arg["on"] ?? throw new ToolFailure("Не указана колонка on."));
            var onRight = other.ColumnIndex((string)arg["onRight"] ?? (string)arg["on"]);
            var pick = (arg["select"] as JArray)?.Select(t => (string)t).ToList() ?? other.Columns.Where((c, i) => i != onRight).ToList();
            var pickIndexes = pick.Select(n => other.ColumnIndex(n)).ToArray();
            var prefix = (string)arg["prefix"] ?? "";

            var firstByKey = new Dictionary<string, object[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in other.Rows)
            {
                var key = Cells.Text(row[onRight]);
                if (key.Length > 0 && !firstByKey.ContainsKey(key))
                    firstByKey[key] = row;
            }
            var newNames = pick.Select(n => prefix + n).ToArray();
            if (newNames.Any(n => table.Columns.Any(c => string.Equals(c, n, StringComparison.OrdinalIgnoreCase))))
                throw new ToolFailure("Колонки присоединяемого набора совпадают с имеющимися: задай prefix или select.");
            table.Rows = table.Rows.Select(r =>
            {
                firstByKey.TryGetValue(Cells.Text(r[onLeft]), out var match);
                return r.Concat(pickIndexes.Select(i => match?[i])).ToArray();
            }).ToList();
            table.Columns = table.Columns.Concat(newNames).ToArray();
        }
    }
}
