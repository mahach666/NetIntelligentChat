using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace NetIntelligentChat.Core.Chat
{
    public enum MdBlockKind
    {
        Paragraph,
        Heading,
        Bullet,
        Numbered,

        /// <summary>Code and tables without a header separator row: monospaced text, nothing is parsed inside.</summary>
        Preformatted,

        /// <summary>A markup table with a separator row: rows in <see cref="MdBlock.Rows"/>, alignment in <see cref="MdBlock.Alignments"/>.</summary>
        Table,

        /// <summary>Lines starting with "&gt;": a quote; the text is in <see cref="MdBlock.Inlines"/>.</summary>
        Quote,
    }

    public enum MdInlineKind
    {
        Text,
        Bold,
        Code,
        LineBreak,
        Italic,

        /// <summary>[text](address): shown as text with the address after it, it is not clickable.</summary>
        Link,
    }

    public sealed class MdInline
    {
        public MdInlineKind Kind { get; set; }
        public string Text { get; set; }

        /// <summary>The address of a <see cref="MdInlineKind.Link"/>.</summary>
        public string Url { get; set; }
    }

    public sealed class MdBlock
    {
        public MdBlockKind Kind { get; set; }

        /// <summary>Heading level (1–6) or the number of a numbered list item.</summary>
        public int Number { get; set; }

        public List<MdInline> Inlines { get; } = new List<MdInline>();

        /// <summary>Text of a Preformatted block.</summary>
        public string Text { get; set; }

        /// <summary>The language given after the opening ``` (for example json), or null. Only for code blocks.</summary>
        public string Language { get; set; }

        /// <summary>Table rows (the first row is the header if <see cref="HasHeader"/>); all rows have the same length. The source text is in <see cref="Text"/>.</summary>
        public List<string[]> Rows { get; } = new List<string[]>();

        public bool HasHeader { get; set; }

        /// <summary>Column alignment of the table: "left", "right" or "center".</summary>
        public string[] Alignments { get; set; } = new string[0];
    }

    /// <summary>
    /// Minimal parsing of the markup in model answers: paragraphs, headings, lists, quotes, code blocks and tables, **bold**, *italic* and `code`.
    /// An answer arrives as a stream, so an unclosed code block and an unfinished emphasis are shown as they are, without errors.
    /// A link [text](address) is shown as text with the address in brackets and is not clickable; images are not expanded.
    /// </summary>
    public static class MarkdownLite
    {
        private static readonly Regex Heading = new Regex(@"^\s{0,3}(#{1,6})\s+(.*?)\s*#*\s*$", RegexOptions.Compiled);
        private static readonly Regex Bullet = new Regex(@"^\s*[-*+]\s+(.*)$", RegexOptions.Compiled);
        private static readonly Regex Numbered = new Regex(@"^\s*(\d{1,4})[.)]\s+(.*)$", RegexOptions.Compiled);
        private static readonly Regex QuoteLine = new Regex(@"^\s{0,3}>\s?(.*)$", RegexOptions.Compiled);
        private static readonly Regex Link = new Regex(@"^\[([^\[\]\r\n]+)\]\(([^\s()]+)\)", RegexOptions.Compiled);

        public static List<MdBlock> Parse(string markdown)
        {
            var blocks = new List<MdBlock>();
            if (string.IsNullOrEmpty(markdown))
                return blocks;

            var lines = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            var paragraph = new List<string>();
            var table = new List<string>();
            var quote = new List<string>();

            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                var quoted = QuoteLine.Match(line);
                if (quoted.Success)
                {
                    FlushParagraph(blocks, paragraph);
                    FlushTable(blocks, table);
                    quote.Add(quoted.Groups[1].Value);
                    continue;
                }
                FlushQuote(blocks, quote);

                if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
                {
                    FlushParagraph(blocks, paragraph);
                    FlushTable(blocks, table);
                    var info = line.TrimStart().Substring(3).Trim();
                    var language = info.Length == 0 ? null : info.Split(' ', '\t')[0];
                    var code = new List<string>();
                    for (i++; i < lines.Length && !lines[i].TrimStart().StartsWith("```", StringComparison.Ordinal); i++)
                        code.Add(lines[i]);
                    blocks.Add(new MdBlock { Kind = MdBlockKind.Preformatted, Text = string.Join("\n", code), Language = language });
                    continue;
                }

                if (line.TrimStart().StartsWith("|", StringComparison.Ordinal))
                {
                    FlushParagraph(blocks, paragraph);
                    table.Add(line.TrimEnd());
                    continue;
                }
                FlushTable(blocks, table);

                if (string.IsNullOrWhiteSpace(line))
                {
                    FlushParagraph(blocks, paragraph);
                    continue;
                }

                var heading = Heading.Match(line);
                if (heading.Success)
                {
                    FlushParagraph(blocks, paragraph);
                    var block = new MdBlock { Kind = MdBlockKind.Heading, Number = heading.Groups[1].Length };
                    block.Inlines.AddRange(ParseInlines(heading.Groups[2].Value));
                    blocks.Add(block);
                    continue;
                }

                var bullet = Bullet.Match(line);
                if (bullet.Success)
                {
                    FlushParagraph(blocks, paragraph);
                    var block = new MdBlock { Kind = MdBlockKind.Bullet };
                    block.Inlines.AddRange(ParseInlines(bullet.Groups[1].Value));
                    blocks.Add(block);
                    continue;
                }

                var numbered = Numbered.Match(line);
                if (numbered.Success)
                {
                    FlushParagraph(blocks, paragraph);
                    var block = new MdBlock { Kind = MdBlockKind.Numbered, Number = int.Parse(numbered.Groups[1].Value) };
                    block.Inlines.AddRange(ParseInlines(numbered.Groups[2].Value));
                    blocks.Add(block);
                    continue;
                }

                paragraph.Add(line);
            }
            FlushParagraph(blocks, paragraph);
            FlushTable(blocks, table);
            FlushQuote(blocks, quote);
            return blocks;
        }

        private static void FlushQuote(List<MdBlock> blocks, List<string> quote)
        {
            if (quote.Count == 0)
                return;
            var block = new MdBlock { Kind = MdBlockKind.Quote };
            for (var i = 0; i < quote.Count; i++)
            {
                if (i > 0)
                    block.Inlines.Add(new MdInline { Kind = MdInlineKind.LineBreak });
                block.Inlines.AddRange(ParseInlines(quote[i].Trim()));
            }
            blocks.Add(block);
            quote.Clear();
        }

        private static void FlushParagraph(List<MdBlock> blocks, List<string> paragraph)
        {
            if (paragraph.Count == 0)
                return;
            var block = new MdBlock { Kind = MdBlockKind.Paragraph };
            for (var i = 0; i < paragraph.Count; i++)
            {
                if (i > 0)
                    block.Inlines.Add(new MdInline { Kind = MdInlineKind.LineBreak });
                block.Inlines.AddRange(ParseInlines(paragraph[i].Trim()));
            }
            blocks.Add(block);
            paragraph.Clear();
        }

        private static readonly Regex SeparatorCell = new Regex(@"^:?-+:?$", RegexOptions.Compiled);

        /// <summary>
        /// Lines with "|" become a table if the second of them is a header separator (|---|---|). Without a separator it is not a markup table
        /// and the lines stay monospaced text, as before. The answer is a stream: an unfinished last line is padded with empty cells.
        /// </summary>
        private static void FlushTable(List<MdBlock> blocks, List<string> table)
        {
            if (table.Count == 0)
                return;
            var rows = table.Select(SplitRow).ToList();
            var text = string.Join("\n", table);
            table.Clear();
            if (rows.Count < 2 || rows[1].Length == 0 || !rows[1].All(c => SeparatorCell.IsMatch(c)))
            {
                blocks.Add(new MdBlock { Kind = MdBlockKind.Preformatted, Text = text });
                return;
            }

            var columns = rows[0].Length;
            var block = new MdBlock { Kind = MdBlockKind.Table, Text = text, HasHeader = true };
            block.Alignments = Enumerable.Range(0, columns).Select(i =>
            {
                var cell = i < rows[1].Length ? rows[1][i] : "";
                return cell.StartsWith(":", StringComparison.Ordinal) && cell.EndsWith(":", StringComparison.Ordinal) ? "center"
                    : cell.EndsWith(":", StringComparison.Ordinal) ? "right" : "left";
            }).ToArray();
            for (var r = 0; r < rows.Count; r++)
            {
                if (r == 1)
                    continue;
                var cells = new string[columns];
                for (var c = 0; c < columns; c++)
                    cells[c] = c < rows[r].Length ? rows[r][c] : "";
                block.Rows.Add(cells);
            }
            blocks.Add(block);
        }

        /// <summary>Cells of a table row: without the outer "|"; the "|" separator is escaped as "\|".</summary>
        private static string[] SplitRow(string line)
        {
            var text = line.Trim();
            if (text.StartsWith("|", StringComparison.Ordinal))
                text = text.Substring(1);
            if (text.EndsWith("|", StringComparison.Ordinal) && !text.EndsWith("\\|", StringComparison.Ordinal))
                text = text.Substring(0, text.Length - 1);
            var cells = new List<string>();
            var cell = new StringBuilder();
            for (var i = 0; i < text.Length; i++)
            {
                if (text[i] == '\\' && i + 1 < text.Length && text[i + 1] == '|')
                {
                    cell.Append('|');
                    i++;
                }
                else if (text[i] == '|')
                {
                    cells.Add(cell.ToString().Trim());
                    cell.Clear();
                }
                else
                {
                    cell.Append(text[i]);
                }
            }
            cells.Add(cell.ToString().Trim());
            return cells.ToArray();
        }

        /// <summary>**bold**, *italic*, _italic_, `code` and [text](address). An unclosed pair stays plain text.</summary>
        public static List<MdInline> ParseInlines(string text)
        {
            var result = new List<MdInline>();
            var plain = new StringBuilder();
            var i = 0;
            while (i < text.Length)
            {
                if (text[i] == '`')
                {
                    var end = text.IndexOf('`', i + 1);
                    if (end > i + 1)
                    {
                        Flush(result, plain);
                        result.Add(new MdInline { Kind = MdInlineKind.Code, Text = text.Substring(i + 1, end - i - 1) });
                        i = end + 1;
                        continue;
                    }
                }
                else if (text[i] == '*' && i + 1 < text.Length && text[i + 1] == '*')
                {
                    var end = text.IndexOf("**", i + 2, StringComparison.Ordinal);
                    if (end > i + 2)
                    {
                        Flush(result, plain);
                        result.Add(new MdInline { Kind = MdInlineKind.Bold, Text = text.Substring(i + 2, end - i - 2) });
                        i = end + 2;
                        continue;
                    }
                }
                else if (text[i] == '*' && i + 1 < text.Length && text[i + 1] != '*' && !char.IsWhiteSpace(text[i + 1]))
                {
                    var end = FindItalicEnd(text, i + 1, '*');
                    if (end > 0)
                    {
                        Flush(result, plain);
                        result.Add(new MdInline { Kind = MdInlineKind.Italic, Text = text.Substring(i + 1, end - i - 1) });
                        i = end + 1;
                        continue;
                    }
                }
                else if (text[i] == '_' && (i == 0 || !char.IsLetterOrDigit(text[i - 1])) && i + 1 < text.Length && text[i + 1] != '_' && !char.IsWhiteSpace(text[i + 1]))
                {
                    var end = FindItalicEnd(text, i + 1, '_');
                    if (end > 0)
                    {
                        Flush(result, plain);
                        result.Add(new MdInline { Kind = MdInlineKind.Italic, Text = text.Substring(i + 1, end - i - 1) });
                        i = end + 1;
                        continue;
                    }
                }
                else if (text[i] == '[')
                {
                    var link = Link.Match(text.Substring(i));
                    if (link.Success)
                    {
                        Flush(result, plain);
                        result.Add(new MdInline { Kind = MdInlineKind.Link, Text = link.Groups[1].Value, Url = link.Groups[2].Value });
                        i += link.Length;
                        continue;
                    }
                }
                plain.Append(text[i]);
                i++;
            }
            Flush(result, plain);
            return result;
        }

        /// <summary>The closing mark of an italic run, or -1: not after a space, not doubled, and "_" not inside a word (snake_case stays text).</summary>
        private static int FindItalicEnd(string text, int from, char mark)
        {
            for (var j = from; j < text.Length; j++)
            {
                if (text[j] != mark)
                    continue;
                if (char.IsWhiteSpace(text[j - 1]))
                    continue;
                if (j + 1 < text.Length && text[j + 1] == mark)
                {
                    j++;
                    continue;
                }
                if (mark == '_' && j + 1 < text.Length && char.IsLetterOrDigit(text[j + 1]))
                    continue;
                return j > from ? j : -1;
            }
            return -1;
        }

        private static void Flush(List<MdInline> result, StringBuilder plain)
        {
            if (plain.Length == 0)
                return;
            result.Add(new MdInline { Kind = MdInlineKind.Text, Text = plain.ToString() });
            plain.Clear();
        }
    }
}
