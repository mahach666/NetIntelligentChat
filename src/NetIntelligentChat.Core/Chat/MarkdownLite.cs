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

        /// <summary>Код и таблицы без строки-разделителя заголовка: моноширинный текст без разбора внутри.</summary>
        Preformatted,

        /// <summary>Таблица разметки со строкой-разделителем: строки в <see cref="MdBlock.Rows"/>, выравнивание в <see cref="MdBlock.Alignments"/>.</summary>
        Table,
    }

    public enum MdInlineKind
    {
        Text,
        Bold,
        Code,
        LineBreak,
    }

    public sealed class MdInline
    {
        public MdInlineKind Kind { get; set; }
        public string Text { get; set; }
    }

    public sealed class MdBlock
    {
        public MdBlockKind Kind { get; set; }

        /// <summary>Уровень заголовка (1–6) или номер пункта нумерованного списка.</summary>
        public int Number { get; set; }

        public List<MdInline> Inlines { get; } = new List<MdInline>();

        /// <summary>Текст блока Preformatted.</summary>
        public string Text { get; set; }

        /// <summary>Язык, указанный после открывающих ``` (например, json), или null. Только у блоков кода.</summary>
        public string Language { get; set; }

        /// <summary>Строки таблицы (первая строка заголовок, если <see cref="HasHeader"/>); все строки одной длины. Исходный текст лежит в <see cref="Text"/>.</summary>
        public List<string[]> Rows { get; } = new List<string[]>();

        public bool HasHeader { get; set; }

        /// <summary>Выравнивание столбцов таблицы: «left», «right» или «center».</summary>
        public string[] Alignments { get; set; } = new string[0];
    }

    /// <summary>
    /// Минимальный разбор разметки ответов модели: абзацы, заголовки, списки, блоки кода и таблицы, **жирный** и `код`.
    /// Ответ приходит потоком, поэтому незакрытый блок кода и недописанное выделение показываются как есть, без ошибок.
    /// Ссылки и картинки не разворачиваются: текст ответа остаётся текстом.
    /// </summary>
    public static class MarkdownLite
    {
        private static readonly Regex Heading = new Regex(@"^\s{0,3}(#{1,6})\s+(.*?)\s*#*\s*$", RegexOptions.Compiled);
        private static readonly Regex Bullet = new Regex(@"^\s*[-*+]\s+(.*)$", RegexOptions.Compiled);
        private static readonly Regex Numbered = new Regex(@"^\s*(\d{1,4})[.)]\s+(.*)$", RegexOptions.Compiled);

        public static List<MdBlock> Parse(string markdown)
        {
            var blocks = new List<MdBlock>();
            if (string.IsNullOrEmpty(markdown))
                return blocks;

            var lines = markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            var paragraph = new List<string>();
            var table = new List<string>();

            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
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
            return blocks;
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
        /// Строки с «|» становятся таблицей, если вторая из них разделитель заголовка (|---|---|). Без разделителя это не таблица разметки,
        /// и строки остаются моноширинным текстом, как раньше. Ответ идёт потоком: недописанная последняя строка добивается пустыми ячейками.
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

        /// <summary>Ячейки строки таблицы: без крайних «|», разделитель «|» экранируется как «\|».</summary>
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

        /// <summary>**жирный** и `код`. Незакрытая пара остаётся обычным текстом.</summary>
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
                plain.Append(text[i]);
                i++;
            }
            Flush(result, plain);
            return result;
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
