using System.Linq;
using NetIntelligentChat.Core.Chat;
using Xunit;

namespace NetIntelligentChat.Core.Tests
{
    public class MarkdownLiteTests
    {
        [Fact]
        public void Plain_text_is_one_paragraph_and_lines_become_breaks()
        {
            var blocks = MarkdownLite.Parse("first\nsecond\n\nthird");

            Assert.Equal(2, blocks.Count);
            Assert.Equal(MdBlockKind.Paragraph, blocks[0].Kind);
            Assert.Equal(new[] { MdInlineKind.Text, MdInlineKind.LineBreak, MdInlineKind.Text }, blocks[0].Inlines.Select(i => i.Kind).ToArray());
        }

        [Fact]
        public void Headings_lists_and_code_are_recognised()
        {
            var blocks = MarkdownLite.Parse("## Result\n- one\n* two\n3. three\n```\nvar x = 1;\n```\nend");

            Assert.Equal(new[] { MdBlockKind.Heading, MdBlockKind.Bullet, MdBlockKind.Bullet, MdBlockKind.Numbered, MdBlockKind.Preformatted, MdBlockKind.Paragraph },
                blocks.Select(b => b.Kind).ToArray());
            Assert.Equal(2, blocks[0].Number);
            Assert.Equal(3, blocks[3].Number);
            Assert.Equal("var x = 1;", blocks[4].Text);
        }

        [Fact]
        public void Code_fence_keeps_its_language_for_the_block_header()
        {
            var blocks = MarkdownLite.Parse("```json extra\n{ \"a\": 1 }\n```\n```\nno language\n```");

            Assert.Equal("json", blocks[0].Language);
            Assert.Equal("{ \"a\": 1 }", blocks[0].Text);
            Assert.Null(blocks[1].Language);
        }

        [Fact]
        public void Unclosed_code_fence_while_streaming_is_shown_as_code()
        {
            var blocks = MarkdownLite.Parse("```\nline1\nline2");

            Assert.Single(blocks);
            Assert.Equal("line1\nline2", blocks[0].Text);
        }

        [Fact]
        public void Table_with_header_separator_becomes_a_table_with_alignment()
        {
            var blocks = MarkdownLite.Parse("| Name | Count | Total |\n|:---|---:|:---:|\n| `a` | 1 | **yes** |\n| b \\| c | 22 |");

            Assert.Single(blocks);
            var table = blocks[0];
            Assert.Equal(MdBlockKind.Table, table.Kind);
            Assert.True(table.HasHeader);
            Assert.Equal(new[] { "left", "right", "center" }, table.Alignments);
            Assert.Equal(3, table.Rows.Count);
            Assert.Equal(new[] { "Name", "Count", "Total" }, table.Rows[0]);
            Assert.Equal(new[] { "`a`", "1", "**yes**" }, table.Rows[1]);
            // An unfinished row is padded with an empty cell, "\|" stays a character inside the cell.
            Assert.Equal(new[] { "b | c", "22", "" }, table.Rows[2]);
            Assert.Contains("|:---|---:|:---:|", table.Text);
        }

        [Fact]
        public void Pipe_lines_without_a_header_separator_stay_preformatted_text()
        {
            var blocks = MarkdownLite.Parse("| a | b |\n| 1 | 2 |");

            Assert.Single(blocks);
            Assert.Equal(MdBlockKind.Preformatted, blocks[0].Kind);
            Assert.Contains("| 1 | 2 |", blocks[0].Text);
        }

        [Fact]
        public void Table_that_is_still_streaming_in_does_not_break_parsing()
        {
            var header = MarkdownLite.Parse("| a | b |");
            var separator = MarkdownLite.Parse("| a | b |\n|---|---");
            var half = MarkdownLite.Parse("| a | b |\n|---|---|\n| 1 |");

            Assert.Equal(MdBlockKind.Preformatted, header[0].Kind);
            Assert.Equal(MdBlockKind.Table, separator[0].Kind);
            Assert.Single(separator[0].Rows);
            Assert.Equal(new[] { "1", "" }, half[0].Rows[1]);
        }

        [Fact]
        public void Bold_and_inline_code_are_split_out_and_unclosed_marks_stay_text()
        {
            var inlines = MarkdownLite.ParseInlines("a **bold** and `code` and **unclosed and `also");

            Assert.Equal(new[] { MdInlineKind.Text, MdInlineKind.Bold, MdInlineKind.Text, MdInlineKind.Code, MdInlineKind.Text }, inlines.Select(i => i.Kind).ToArray());
            Assert.Equal("bold", inlines[1].Text);
            Assert.Equal("code", inlines[3].Text);
            Assert.Contains("**unclosed", inlines[4].Text);
        }

        [Fact]
        public void Empty_input_gives_no_blocks()
        {
            Assert.Empty(MarkdownLite.Parse(null));
            Assert.Empty(MarkdownLite.Parse(""));
        }

        [Fact]
        public void Text_with_html_or_links_is_not_expanded()
        {
            var blocks = MarkdownLite.Parse("<script>alert(1)</script> [x](http://e.com)");

            Assert.Equal("<script>alert(1)</script> [x](http://e.com)", blocks[0].Inlines.Single().Text);
        }
    }
}
