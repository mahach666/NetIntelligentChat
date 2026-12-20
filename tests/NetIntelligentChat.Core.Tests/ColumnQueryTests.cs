using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NetIntelligentChat.Core.Data;
using NetIntelligentChat.Core.Tools;
using NetIntelligentChat.Parquet;
using Newtonsoft.Json.Linq;
using Xunit;

namespace NetIntelligentChat.Core.Tests
{
    public class ColumnQueryTests
    {
        [Theory]
        [InlineData(null, 1023, false)]
        [InlineData("", 1024, true)]
        [InlineData(" auto ", 1025, true)]
        [InlineData("true", 1, true)]
        [InlineData("1", 0, false)]
        [InlineData("false", 9999, false)]
        [InlineData("unknown", 9999, false)]
        public void Policy(string setting, int count, bool expected) =>
            Assert.Equal(expected, ParquetTable.ShouldStore(setting, count));

        private sealed class Source : IDataSetPages, IDataSetScan
        {
            public byte[] Bytes;
            public string[] Requested;
            public List<object[]> Read(int offset, int limit, string[] columns) =>
                throw new InvalidOperationException("Unexpected materialization");
            public IEnumerable<object[]> Scan(string[] columns)
            {
                Requested = columns;
                using var stream = new MemoryStream(Bytes);
                foreach (var row in ParquetTable.Scan(stream, columns)) yield return row;
            }
        }

        [Fact]
        public void Filters_and_groups_scan_only_required_columns_and_keep_the_source_paged()
        {
            var source = new Source();
            var store = new DataSetStore { PageFactory = (c, rows) =>
            {
                using var stream = new MemoryStream();
                ParquetTable.Write(stream, c, rows);
                source.Bytes = stream.ToArray();
                return source;
            }};
            var set = store.Add(new[] { "unused", "value", "name", "index" }, Enumerable.Range(0, 2050)
                .Select(i => new object[] { "unused", i % 2 == 0 ? (long?)null : i, i % 2 == 0 ? "B" : "a", i }), "", out _);
            var steps = JArray.Parse(@"[{where:[{column:'INDEX',op:'ge',value:1023}]},
                {select:['name','value']},{group:{by:['name'],aggs:[{op:'count'},{op:'sum',column:'value'},
                {op:'avg',column:'value'},{op:'min',column:'value'},{op:'max',column:'value'},
                {op:'first',column:'value'},{op:'countDistinct',column:'value'},{op:'list',column:'name'}]}},{sort:['name']}]");
            var result = DataSetOps.Run(set, steps, store.Get);
            Assert.Equal(new[] { "index", "name", "value" }, source.Requested);
            Assert.Equal(new object[] { "a", 514L, 514L * 1536, 1536d, 1023L, 2049L, 1023L, 514L, "a" }, result.Rows[0]);
            Assert.Equal(new object[] { "B", 513L, null, null, null, null, null, 0L, "B" }, result.Rows[1]);
            var count = DataSetOps.Run(set, JArray.Parse("[{group:{}}]"), store.Get);
            Assert.Empty(source.Requested);
            Assert.Equal(2050L, count.Rows.Single().Single());
            Assert.Equal(2050, set.Column("name").Count);
            Assert.Equal(new[] { "name" }, source.Requested);
            Assert.Throws<ToolFailure>(() => DataSetOps.Run(set, JArray.Parse("[{select:['name']},{where:{column:'value'}}]"), store.Get));
        }

        [Theory]
        [InlineData("[{group:{by:'name'}}]")]
        [InlineData("[{group:{aggs:['sum']}}]")]
        [InlineData("[{group:{by:['name'],aggs:[{op:'count',as:'Name'}]}}]")]
        [InlineData("[{where:[{column:'name'},'bad']}]")]
        public void Invalid_steps_fail_before_reading_the_data(string steps)
        {
            Assert.Throws<ToolFailure>(() => DataSetOps.Query(new[] { "name" },
                fields => throw new InvalidOperationException(), JArray.Parse(steps), out _));
        }

        [Fact]
        public void Explicit_field_aliases_are_identical_in_conditions_and_aggregates()
        {
            var steps = JArray.Parse("[{where:{field:'n',op:'gt',value:1}},{group:{aggs:[{op:'sum',field:'n'}]}}]");
            var source = new DataSet("s", "", new[] { "n" }, new List<object[]> { new object[] { 1 }, new object[] { 2 } });
            var rows = DataSetOps.Run(source, steps, null);
            var scan = DataSetOps.Query(source.Columns, cols => source.Rows, steps, out _);
            Assert.Equal("sum_n", scan.Columns.Single());
            Assert.Equal(2L, scan.Rows.Single().Single());
            Assert.Equal(rows.Rows.Single(), scan.Rows.Single());
            steps[1]["group"]["aggs"][0]["column"] = "other";
            Assert.Throws<ToolFailure>(() => DataSetOps.Run(source, steps, null));
        }

        [Fact]
        public void Filter_page_tracks_full_total_and_ungrouped_empty_count_is_zero()
        {
            string[] columns = { "n", "unused" };
            IEnumerable<object[]> Read(string[] fields) => Enumerable.Range(0, 10).Select(i => new object[] { i });
            var result = DataSetOps.Query(columns, Read, JArray.Parse(@"[{whereAny:[{column:'n',op:'lt',value:3},
                {column:'n',op:'gt',value:7}]},{select:['n']}]"), out var total, 2, 2);
            Assert.Equal(5, total);
            Assert.Equal(new[] { 2, 8 }, result.Rows.Select(r => (int)r[0]));
            Assert.Equal(0L, DataSetOps.Query(columns, Read,
                JArray.Parse("[{where:{column:'n',op:'gt',value:10}},{group:{}}]"), out _).Rows.Single().Single());
            Assert.Throws<ToolFailure>(() => DataSetOps.Query(columns, Read, JArray.Parse("[{unknown:1}]"), out _));
        }
    }
}
