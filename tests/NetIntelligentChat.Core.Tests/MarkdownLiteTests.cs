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
        public void Html_is_not_expanded_and_a_link_keeps_its_address_visible()
        {
            var blocks = MarkdownLite.Parse("<script>alert(1)</script> [x](http://e.com)");

            var inlines = blocks[0].Inlines;
            Assert.Equal(2, inlines.Count);
            Assert.Equal(MdInlineKind.Text, inlines[0].Kind);
            Assert.Equal("<script>alert(1)</script> ", inlines[0].Text);
            Assert.Equal(MdInlineKind.Link, inlines[1].Kind);
            Assert.Equal("x", inlines[1].Text);
            Assert.Equal("http://e.com", inlines[1].Url);
        }

        [Fact]
        public void Italic_with_stars_and_underscores_is_split_out()
        {
            var inlines = MarkdownLite.ParseInlines("a *slanted* and _also slanted_ word");

            Assert.Equal(new[] { MdInlineKind.Text, MdInlineKind.Italic, MdInlineKind.Text, MdInlineKind.Italic, MdInlineKind.Text }, inlines.Select(i => i.Kind).ToArray());
            Assert.Equal("slanted", inlines[1].Text);
            Assert.Equal("also slanted", inlines[3].Text);
        }

        [Theory]
        [InlineData("my_variable_name stays text")]
        [InlineData("2 * 3 * 4 is a product")]
        [InlineData("unfinished *emphasis")]
        [InlineData("a_b and c_d")]
        public void Marks_that_are_not_emphasis_stay_text(string text)
        {
            var inlines = MarkdownLite.ParseInlines(text);

            Assert.All(inlines, i => Assert.Equal(MdInlineKind.Text, i.Kind));
            Assert.Equal(text, string.Concat(inlines.Select(i => i.Text)));
        }

        [Fact]
        public void Bold_keeps_working_next_to_italic()
        {
            var inlines = MarkdownLite.ParseInlines("**bold** and *italic*");

            Assert.Equal(new[] { MdInlineKind.Bold, MdInlineKind.Text, MdInlineKind.Italic }, inlines.Select(i => i.Kind).ToArray());
        }

        [Fact]
        public void A_link_is_split_into_text_and_address()
        {
            var inlines = MarkdownLite.ParseInlines("see [the page](https://example.com/a?b=1) now");

            Assert.Equal(new[] { MdInlineKind.Text, MdInlineKind.Link, MdInlineKind.Text }, inlines.Select(i => i.Kind).ToArray());
            Assert.Equal("the page", inlines[1].Text);
            Assert.Equal("https://example.com/a?b=1", inlines[1].Url);
        }

        [Theory]
        [InlineData("[just brackets] text")]
        [InlineData("[unfinished](https://example.com")]
        [InlineData("array[0] and f(x)")]
        public void Brackets_without_an_address_stay_text(string text)
        {
            Assert.All(MarkdownLite.ParseInlines(text), i => Assert.Equal(MdInlineKind.Text, i.Kind));
        }

        [Fact]
        public void Lines_with_a_greater_sign_become_one_quote_block()
        {
            var blocks = MarkdownLite.Parse("before\n> first line\n> second **line**\nafter");

            Assert.Equal(new[] { MdBlockKind.Paragraph, MdBlockKind.Quote, MdBlockKind.Paragraph }, blocks.Select(b => b.Kind).ToArray());
            Assert.Equal(new[] { MdInlineKind.Text, MdInlineKind.LineBreak, MdInlineKind.Text, MdInlineKind.Bold }, blocks[1].Inlines.Select(i => i.Kind).ToArray());
        }

        [Fact]
        public void A_quote_at_the_end_of_a_stream_is_kept()
        {
            var blocks = MarkdownLite.Parse("> only a quote");

            Assert.Equal(MdBlockKind.Quote, Assert.Single(blocks).Kind);
        }

        [Fact]
        public void A_greater_sign_inside_a_code_block_is_not_a_quote()
        {
            var blocks = MarkdownLite.Parse("```\n> not a quote\n```");

            Assert.Equal(MdBlockKind.Preformatted, Assert.Single(blocks).Kind);
        }
    }
}
