using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NetIntelligentChat.Core.Tools;
using Newtonsoft.Json.Linq;

namespace NetIntelligentChat.Core.Data
{
    public static partial class DataSetOps
    {
        // Filters and projections can be composed before the first reduction. Later steps
        // (e.g. sorting the groups) operate on its result using the regular pipeline.
        private static int ScanPrefix(JArray steps)
        {
            var n = 0;
            foreach (var token in steps)
            {
                if (!(token is JObject step) || step.Count != 1) break;
                var op = step.Properties().First().Name;
                if (op == "group") return n + 1;
                if (op != "where" && op != "whereAny" && op != "select") break;
                n++;
            }
            return n;
        }

        /// <summary>Plan the projection before opening the stream. Retain only the requested page and aggregation state.</summary>
        public static Table Query(string[] columns, Func<string[], IEnumerable<object[]>> scan,
            JArray steps, out int total, int skip = 0, int take = int.MaxValue)
        {
            if (steps == null || steps.Count == 0 || ScanPrefix(steps) != steps.Count)
                throw new ToolFailure("Expected where, whereAny or select steps and an optional final group.");
            if (skip < 0 || take < 0) throw new ToolFailure("Negative page offset or size.");
            var input = new List<string>();
            var schema = new Table { Columns = columns };
            int Bind(string name)
            {
                var actual = schema.Columns[schema.Index(name)];
                var index = input.IndexOf(actual);
                if (index >= 0) return index;
                input.Add(actual);
                return input.Count - 1;
            }

            var filters = new List<Func<object[], bool>>();
            Func<IEnumerable<object[]>, IEnumerable<object[]>> reduce = null;
            for (var i = 0; i < steps.Count; i++)
            {
                var p = ((JObject)steps[i]).Properties().Single();
                try
                {
                    switch (p.Name)
                    {
                        case "where":
                        case "whereAny":
                            var tests = Conditions(p.Value).Select(c => Predicate(c, Bind(c.Column))).ToArray();
                            var all = p.Name == "where";
                            filters.Add(row => all ? tests.All(t => t(row)) : tests.Any(t => t(row)));
                            break;
                        case "select":
                            var selected = p.Value as JArray ?? throw new ToolFailure("Expected a list of columns.");
                            if (selected.Count == 0) throw new ToolFailure("The list of columns is empty.");
                            schema.Columns = selected.Select(c => schema.Columns[schema.Index((string)c)]).ToArray();
                            break;
                        case "group":
                            reduce = BindGroup(schema, p.Value as JObject ?? throw new ToolFailure("Expected a group object."), Bind);
                            break;
                    }
                }
                catch (ToolFailure ex)
                {
                    throw new ToolFailure("Step " + (i + 1) + " (" + p.Name + "): " + ex.Message);
                }
            }
            var output = reduce == null ? schema.Columns.Select(Bind).ToArray() : null;
            var source = scan(input.ToArray()).Where(r => filters.All(test => test(r)));
            total = 0;
            schema.Rows = new List<object[]>();
            try
            {
                foreach (var row in reduce == null ? source : reduce(source))
                {
                    if (total++ < skip || schema.Rows.Count == take) continue;
                    schema.Rows.Add(output == null ? row : output.Select(i => row[i]).ToArray());
                }
            }
            catch (RegexMatchTimeoutException)
            {
                throw new ToolFailure("The regular expression ran for too long.");
            }
            return schema;
        }

        private static Func<IEnumerable<object[]>, IEnumerable<object[]>> BindGroup(Table schema, JObject arg, Func<string, int> bind)
        {
            if (arg["by"] != null && (!(arg["by"] is JArray byArray) || byArray.Any(t => t.Type != JTokenType.String)))
                throw new ToolFailure("group.by must be an array of column names.");
            if (arg["aggs"] != null && (!(arg["aggs"] is JArray aggArray) || aggArray.Any(t => !(t is JObject))))
                throw new ToolFailure("group.aggs must be an array of aggregation objects.");
            var by = (arg["by"] as JArray)?.Select(t => (string)t).ToArray() ?? Array.Empty<string>();
            var keys = by.Select(bind).ToArray();
            var names = by.Select(n => schema.Columns[schema.Index(n)]).ToList();
            var aggs = (arg["aggs"] as JArray)?.OfType<JObject>().ToList() ?? new List<JObject>();
            if (aggs.Count == 0) aggs.Add(new JObject());
            var specs = aggs.Select(a =>
            {
                var op = ((string)a["op"] ?? "count").Trim();
                var column = InputColumn(a);
                if (op != "count" && column == null) throw new ToolFailure(op + " needs a column.");
                if (column != null) schema.Index(column);
                if (!new[] { "count", "countDistinct", "sum", "avg", "min", "max", "first", "list" }.Contains(op))
                    throw new ToolFailure("unknown aggregation “" + op + "”. Available: count, countDistinct, sum, avg, min, max, first, list.");
                var name = (string)a["as"] ?? (op == "count" ? op : op + "_" + column);
                if (string.IsNullOrWhiteSpace(name) || names.Contains(name, StringComparer.OrdinalIgnoreCase))
                    throw new ToolFailure("Use unique, non-empty aggregation aliases (as).");
                names.Add(name);
                return (Op: op, Index: op == "count" ? -1 : bind(column));
            }).ToArray();
            schema.Columns = names.ToArray();

            return rows =>
            {
                var groups = new List<(object[] Key, Accumulator[] Values)>();
                var lookup = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                Accumulator[] Create() => specs.Select(s => new Accumulator(s.Op, s.Index)).ToArray();
                if (keys.Length == 0)
                {
                    groups.Add((Array.Empty<object>(), Create()));
                    lookup.Add("", 0);
                }
                foreach (var row in rows)
                {
                    var key = keys.Length == 0 ? "" : string.Concat(keys.Select(i =>
                    {
                        var text = Cells.Text(row[i]);
                        return text.Length + ":" + text;
                    }));
                    if (!lookup.TryGetValue(key, out var index))
                    {
                        index = groups.Count;
                        lookup.Add(key, index);
                        groups.Add((keys.Select(i => row[i]).ToArray(), Create()));
                    }
                    foreach (var value in groups[index].Values) value.Add(row);
                }
                return groups.Select(g => g.Key.Concat(g.Values.Select(a => a.Result())).ToArray());
            };
        }

        private sealed class Accumulator
        {
            private readonly string _op;
            private readonly int _index;
            private readonly HashSet<string> _seen;
            private readonly List<string> _list;
            private long _count;
            private double _sum;
            private object _value;

            public Accumulator(string op, int index)
            {
                _op = op;
                _index = index;
                if (op == "countDistinct" || op == "list") _seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (op == "list") _list = new List<string>();
            }

            public void Add(object[] row)
            {
                if (_op == "count") { _count++; return; }
                var value = row[_index];
                if (Cells.IsEmpty(value)) return;
                switch (_op)
                {
                    case "sum":
                    case "avg":
                        if (Cells.TryNumber(value, out var number)) { _sum += number; _count++; }
                        break;
                    case "countDistinct":
                    case "list":
                        if (_list?.Count == 20) return;
                        var text = Cells.Text(value);
                        if (text.Length > 0 && _seen.Add(text)) _list?.Add(text);
                        break;
                    case "first": _value ??= value; break;
                    case "min": if (_value == null || Cells.Compare(value, _value) < 0) _value = value; break;
                    case "max": if (_value == null || Cells.Compare(value, _value) > 0) _value = value; break;
                }
            }

            public object Result()
            {
                switch (_op)
                {
                    case "count": return _count;
                    case "countDistinct": return (long)_seen.Count;
                    case "list": return string.Join("; ", _list);
                    case "sum": return _count == 0 ? null : Whole(_sum);
                    case "avg": return _count == 0 ? null : Round(_sum / _count);
                    default: return _value;
                }
            }
        }
    }
}
