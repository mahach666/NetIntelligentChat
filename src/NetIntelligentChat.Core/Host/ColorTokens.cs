using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace NetIntelligentChat.Core.Host
{
    /// <summary>A piece of a line of a confirmation card: plain text, or a colour written as <c>#RRGGBB</c> / <c>#AARRGGBB</c>.</summary>
    internal sealed class ColorPart
    {
        private ColorPart(string text, bool isColor, uint argb)
        {
            Text = text;
            IsColor = isColor;
            Argb = argb;
        }

        /// <summary>The text of the piece: for a colour, exactly as it was written (<c>#FF8800</c>).</summary>
        public string Text { get; }

        public bool IsColor { get; }

        /// <summary>The colour as 0xAARRGGBB (the alpha is 0xFF when only six digits were written). 0 for a text piece.</summary>
        public uint Argb { get; }

        public static ColorPart Plain(string text) => new ColorPart(text, false, 0);

        public static ColorPart Color(string text, uint argb) => new ColorPart(text, true, argb);
    }

    /// <summary>
    /// Finds colours in the lines of a confirmation card, so that the card can show a swatch next to the colour a tool is about to use
    /// (a remark in red, a highlight in yellow). Only the unambiguous spelling counts: <c>#RRGGBB</c> or <c>#AARRGGBB</c> (the same order as in WPF
    /// and in <c>#AARRGGBB</c> strings of Pilot markups) on its own, not inside a longer word, number or link. A colour name is not guessed:
    /// the module that builds the line writes the resolved value next to it (<c>#FF0000 (red)</c>). With <c>numbersAreIds</c>
    /// (<see cref="ChatProfile.HashNumbersAreIds"/>) decimal digits alone are the id of an element, not a colour.
    /// </summary>
    internal static class ColorTokens
    {
        private static readonly Regex Pattern = new Regex(
            @"(?<![\p{L}\p{N}_#/&])#(?:[0-9A-Fa-f]{8}|[0-9A-Fa-f]{6})(?![\p{L}\p{N}_])",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);

        /// <summary>The line cut into text and colours, in order. A line without colours gives one text piece; an empty line gives none.</summary>
        public static IReadOnlyList<ColorPart> Split(string text, bool numbersAreIds = false)
        {
            var parts = new List<ColorPart>();
            if (string.IsNullOrEmpty(text))
                return parts;
            var from = 0;
            foreach (Match match in Pattern.Matches(text))
            {
                var digits = match.Value.Substring(1);
                if (numbersAreIds && digits.All(c => c >= '0' && c <= '9'))
                    continue;
                if (match.Index > from)
                    parts.Add(ColorPart.Plain(text.Substring(from, match.Index - from)));
                var value = uint.Parse(digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                parts.Add(ColorPart.Color(match.Value, digits.Length == 6 ? 0xFF000000u | value : value));
                from = match.Index + match.Length;
            }
            if (from < text.Length)
                parts.Add(ColorPart.Plain(text.Substring(from)));
            return parts;
        }

        public static bool HasColor(string text, bool numbersAreIds = false) => Split(text, numbersAreIds).Any(part => part.IsColor);
    }
}
