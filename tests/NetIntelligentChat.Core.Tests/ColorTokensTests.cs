using System.Linq;
using NetIntelligentChat.Core.Host;
using Xunit;

namespace NetIntelligentChat.Core.Tests
{
    /// <summary>The colours that the confirmation card shows as swatches: only the unambiguous <c>#RRGGBB</c> / <c>#AARRGGBB</c> spelling.</summary>
    public class ColorTokensTests
    {
        [Fact]
        public void A_line_without_colours_stays_one_piece_of_text()
        {
            var parts = ColorTokens.Split("Text: Check the drawings of sheet 12");

            Assert.Single(parts);
            Assert.False(parts[0].IsColor);
            Assert.Equal("Text: Check the drawings of sheet 12", parts[0].Text);
            Assert.False(ColorTokens.HasColor("Text: Check the drawings of sheet 12"));
        }

        [Fact]
        public void An_empty_line_has_no_pieces()
        {
            Assert.Empty(ColorTokens.Split(""));
            Assert.Empty(ColorTokens.Split(null));
            Assert.False(ColorTokens.HasColor(null));
        }

        [Fact]
        public void Six_digits_are_opaque_and_the_text_around_is_kept()
        {
            var parts = ColorTokens.Split("highlight “burned” p. 1, color #FFFF00 (yellow) — typo");

            Assert.Equal(3, parts.Count);
            Assert.Equal("highlight “burned” p. 1, color ", parts[0].Text);
            Assert.True(parts[1].IsColor);
            Assert.Equal("#FFFF00", parts[1].Text);
            Assert.Equal(0xFFFFFF00u, parts[1].Argb);
            Assert.Equal(" (yellow) — typo", parts[2].Text);
            Assert.Equal("highlight “burned” p. 1, color #FFFF00 (yellow) — typo", string.Concat(parts.Select(p => p.Text)));
        }

        [Fact]
        public void Eight_digits_are_alpha_first()
        {
            var parts = ColorTokens.Split("#80FF8800");

            Assert.Single(parts);
            Assert.True(parts[0].IsColor);
            Assert.Equal(0x80FF8800u, parts[0].Argb);
        }

        [Fact]
        public void Lower_case_and_several_colours_in_one_line()
        {
            var parts = ColorTokens.Split("#ff0000 and #00ff00");

            Assert.Equal(new[] { true, false, true }, parts.Select(p => p.IsColor).ToArray());
            Assert.Equal(0xFFFF0000u, parts[0].Argb);
            Assert.Equal(0xFF00FF00u, parts[2].Argb);
        }

        [Theory]
        [InlineData("#FFF")]                       // three digits: too short to be sure
        [InlineData("#FF00001")]                   // seven digits: not a colour
        [InlineData("#FF00FF00FF")]                // ten digits
        [InlineData("#GG0000")]                    // not hex
        [InlineData("issue#123456")]               // glued to a word
        [InlineData("https://example.com/a#aabbcc")] // an anchor of a link
        [InlineData("##FF0000")]
        [InlineData("#FF0000x")]
        public void Anything_else_is_plain_text(string line)
        {
            Assert.False(ColorTokens.HasColor(line));
            var parts = ColorTokens.Split(line);
            Assert.Single(parts);
            Assert.False(parts[0].IsColor);
            Assert.Equal(line, parts[0].Text);
        }

        [Theory]
        [InlineData("(#FF0000)")]
        [InlineData("color: #FF0000.")]
        [InlineData("#FF0000, #00FF00")]
        public void Punctuation_around_a_colour_is_fine(string line) => Assert.True(ColorTokens.HasColor(line));

        [Theory]
        [InlineData("#392205 450x200 at (20398.841, 37910.952, 94.172) mm")]
        [InlineData("Remaining annotation-model: #892581 / #531143")]
        [InlineData("Object style «Walls» (#12345678)")]
        [InlineData("#000000")]
        public void Numbers_are_ids_when_the_host_says_so(string line)
        {
            Assert.True(ColorTokens.HasColor(line));
            Assert.False(ColorTokens.HasColor(line, numbersAreIds: true));
            var part = Assert.Single(ColorTokens.Split(line, numbersAreIds: true));
            Assert.False(part.IsColor);
            Assert.Equal(line, part.Text);
        }

        [Fact]
        public void Colours_stay_next_to_ids()
        {
            var parts = ColorTokens.Split("#392205 → #E64B35, black #FF000000, #12345e", numbersAreIds: true);

            Assert.Equal(new[] { "#E64B35", "#FF000000", "#12345e" }, parts.Where(p => p.IsColor).Select(p => p.Text).ToArray());
            Assert.Equal(new[] { 0xFFE64B35u, 0xFF000000u, 0xFF12345Eu }, parts.Where(p => p.IsColor).Select(p => p.Argb).ToArray());
            Assert.Equal("#392205 → #E64B35, black #FF000000, #12345e", string.Concat(parts.Select(p => p.Text)));
        }
    }
}
