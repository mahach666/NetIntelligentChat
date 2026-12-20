using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using NetIntelligentChat.Core.Data;
using NetIntelligentChat.Parquet;
using Newtonsoft.Json.Linq;
using Xunit;

namespace NetIntelligentChat.Core.Tests
{
    public class ParquetTableTests
    {
        [Fact]
        public void Projection_crosses_groups_and_preserves_values()
        {
            using var stream = new MemoryStream();
            var rows = Enumerable.Range(0, 2050).Select(i => new object[]
            {
                i, i % 2 == 0 ? (long?)null : 9007199254740993L, "Проект №" + i, i == 0, 0.25 * i, null,
                i % 2 == 0 ? (object)"2026-01-02T03:04:05+05:00" : 0L, new JRaw("{\"a\":[false,0,null]}")
            }).ToList();
            var columns = new[] { "n", "large", "name", "flag", "amount", "empty", "mix", "attributes" };
            ParquetTable.Write(stream, columns, rows);
            Assert.Equal("PAR1", System.Text.Encoding.ASCII.GetString(stream.ToArray(), 0, 4));
            stream.Position = 0;
            var page = ParquetTable.Read(stream, 1023, 2, new[] { "name", "n", "large", "flag", "amount", "empty", "mix", "attributes" });
            Assert.Equal(2050, page.Total);
            Assert.Equal(2, page.Rows.Count);
            Assert.Equal("Проект №1023", page.Rows[0][0]);
            Assert.Equal(1024, page.Rows[1][1]);
            Assert.Equal(9007199254740993L, page.Rows[0][2]);
            Assert.Null(page.Rows[1][2]);
            Assert.Equal(false, page.Rows[1][3]);
            Assert.Equal(256d, page.Rows[1][4]);
            Assert.Null(page.Rows[1][5]);
            Assert.Equal(0L, page.Rows[0][6]);
            Assert.Equal(rows[0][6], page.Rows[1][6]);
            Assert.Equal("{\"a\":[false,0,null]}", ((JRaw)page.Rows[0][7]).Value);
            stream.Position = 0;
            Assert.Empty(ParquetTable.Read(stream, 2050, 10).Rows);
            stream.Position = 0;
            Assert.Equal(2050, ParquetTable.Read(stream, 0, 0).Total);
            stream.Position = 0;
            Assert.Throws<ArgumentException>(() => ParquetTable.Read(stream, 0, 1, new[] { "missing" }));
        }

        [Fact]
        public void Field_filter_matches_json_objects_even_if_no_fields_match()
        {
            using var stream = new MemoryStream();
            ParquetTable.Write(stream, new[] { "a", "b", "c" }, new[] { new object[] { 1, 2, 3 } });
            stream.Position = 0;
            var page = ParquetTable.ReadFields(stream, 0, 1, new HashSet<string> { "c", "unknown", "a" });
            Assert.Equal(new[] { "a", "c" }, page.Columns);
            Assert.Equal(new object[] { 1, 3 }, page.Rows.Single());
            stream.Position = 0;
            Assert.Empty(ParquetTable.ReadFields(stream, 0, 1, new HashSet<string> { "A" }).Rows.Single());
        }

        [Fact]
        public void Empty_tables_keep_the_schema_and_invalid_inputs_fail()
        {
            using var stream = new MemoryStream();
            ParquetTable.Write(stream, new[] { "a" }, Array.Empty<object[]>());
            stream.Position = 0;
            Assert.Equal(new[] { "a" }, ParquetTable.Read(stream, 0, 10).Columns);
            Assert.Throws<ArgumentException>(() => ParquetTable.Write(stream, new[] { "a", "a" }, Array.Empty<object[]>()));
            Assert.Throws<ArgumentException>(() => ParquetTable.Write(stream, new[] { "a" }, new[] { new object[2] }));
            Assert.Throws<ArgumentOutOfRangeException>(() => ParquetTable.Read(stream, -1, 1));
        }

        private sealed class Pages : IDataSetPages
        {
            public int Reads;
            public List<object[]> Read(int offset, int limit, string[] columns)
            {
                Reads++;
                return Enumerable.Range(0, 5).Skip(offset).Take(limit)
                    .Select(i => columns.Select(c => (object)(c + i)).ToArray()).ToList();
            }
        }

        [Fact]
        public void Stored_sets_load_only_explicit_pages_until_a_full_list_is_requested()
        {
            var pages = new Pages();
            var store = new DataSetStore { PageFactory = (names, rows) => pages };
            var set = store.Add(new[] { "a", "b" }, Enumerable.Repeat(new object[2], 5), "test", out _);
            Assert.Equal(5, set.RowCount);
            Assert.Equal(0, pages.Reads);
            Assert.Equal("b2", set.ReadPage(2, 1, new[] { "B" }).Single().Single());
            Assert.Equal(1, pages.Reads);
            Assert.Equal(5, set.Rows.Count);
            set.Rows[0][0] = "updated";
            Assert.Equal("updated", set.ReadPage(0, 1)[0][0]);
            Assert.Equal(2, pages.Reads);
        }
    }
}
