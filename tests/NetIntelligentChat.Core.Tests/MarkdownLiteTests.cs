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
            var blocks = MarkdownLite.Parse("первая\nвторая\n\nтретья");

            Assert.Equal(2, blocks.Count);
            Assert.Equal(MdBlockKind.Paragraph, blocks[0].Kind);
            Assert.Equal(new[] { MdInlineKind.Text, MdInlineKind.LineBreak, MdInlineKind.Text }, blocks[0].Inlines.Select(i => i.Kind).ToArray());
        }

        [Fact]
        public void Headings_lists_and_code_are_recognised()
        {
            var blocks = MarkdownLite.Parse("## Итог\n- один\n* два\n3. три\n```\nvar x = 1;\n```\nконец");

            Assert.Equal(new[] { MdBlockKind.Heading, MdBlockKind.Bullet, MdBlockKind.Bullet, MdBlockKind.Numbered, MdBlockKind.Preformatted, MdBlockKind.Paragraph },
                blocks.Select(b => b.Kind).ToArray());
            Assert.Equal(2, blocks[0].Number);
            Assert.Equal(3, blocks[3].Number);
            Assert.Equal("var x = 1;", blocks[4].Text);
        }

        [Fact]
        public void Code_fence_keeps_its_language_for_the_block_header()
        {
            var blocks = MarkdownLite.Parse("```json extra\n{ \"a\": 1 }\n```\n```\nбез языка\n```");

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
        public void Table_rows_are_kept_as_preformatted_text()
        {
            var blocks = MarkdownLite.Parse("| a | b |\n|---|---|\n| 1 | 2 |");

            Assert.Single(blocks);
            Assert.Equal(MdBlockKind.Preformatted, blocks[0].Kind);
            Assert.Contains("| 1 | 2 |", blocks[0].Text);
        }

        [Fact]
        public void Bold_and_inline_code_are_split_out_and_unclosed_marks_stay_text()
        {
            var inlines = MarkdownLite.ParseInlines("a **жирный** и `код` и **незакрыто и `тоже");

            Assert.Equal(new[] { MdInlineKind.Text, MdInlineKind.Bold, MdInlineKind.Text, MdInlineKind.Code, MdInlineKind.Text }, inlines.Select(i => i.Kind).ToArray());
            Assert.Equal("жирный", inlines[1].Text);
            Assert.Equal("код", inlines[3].Text);
            Assert.Contains("**незакрыто", inlines[4].Text);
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
