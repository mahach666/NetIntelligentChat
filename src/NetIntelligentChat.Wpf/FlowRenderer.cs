using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using NetIntelligentChat.Core.Chat;
using NetIntelligentChat.Core.Localization;

namespace NetIntelligentChat.Wpf
{
    /// <summary>Превращает разобранную разметку ответа в документ WPF. Документ только читается и выделяется, ссылок и картинок в нём нет.</summary>
    internal static class FlowRenderer
    {
        public static FlowDocument Render(string markdown)
        {
            var document = new FlowDocument { PagePadding = new Thickness(0), LineHeight = 22, FontFamily = UiKit.Font, FontSize = Ui.Message };
            foreach (var block in MarkdownLite.Parse(markdown))
            {
                if (block.Kind == MdBlockKind.Preformatted)
                    document.Blocks.Add(CodeBlock(block.Text ?? "", block.Language));
                else if (block.Kind == MdBlockKind.Table)
                    document.Blocks.Add(TableBlock(block));
                else
                    document.Blocks.Add(ToParagraph(block));
            }
            if (document.Blocks.Count == 0)
                document.Blocks.Add(new Paragraph());
            return document;
        }

        /// <summary>
        /// Блок кода или таблицы: карточка с узкой шапкой (язык слева, «Копировать» справа) и моноширинным текстом под ней
        /// (для «Копировать» нужен RichTextBox с IsDocumentEnabled). Шапка отделена тонкой линией и не наезжает на первую строку кода.
        /// </summary>
        private static BlockUIContainer CodeBlock(string text, string language)
        {
            var box = new TextBox
            {
                Text = text,
                IsReadOnly = true,
                FontFamily = UiKit.Mono,
                FontSize = Ui.Code,
                TextWrapping = TextWrapping.NoWrap,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(14, 10, 14, 12),
            }.Styled("BareTextBox");

            var copy = new Button
            {
                Content = UiKit.IconWithText("copy", Loc.T("Копировать"), 13, Ui.Caption + 0.5),
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 2, 4, 2),
                Padding = new Thickness(7, 2, 8, 2),
            }.Styled("GhostButton");
            copy.Click += (s, e) =>
            {
                if (Clipboard2.TrySetText(text))
                    copy.Content = UiKit.IconWithText("check", Loc.T("Скопировано"), 13, Ui.Caption + 0.5, "Success");
            };

            var label = new TextBlock { Text = language ?? "", FontFamily = UiKit.Mono, FontSize = Ui.Caption, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) }
                .Themed(TextBlock.ForegroundProperty, "Faint");
            var header = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(copy, Dock.Right);
            header.Children.Add(copy);
            header.Children.Add(label);
            var rule = new Border { Height = 1 }.Themed(Border.BackgroundProperty, "Border");

            var panel = new DockPanel();
            DockPanel.SetDock(header, Dock.Top);
            DockPanel.SetDock(rule, Dock.Top);
            panel.Children.Add(header);
            panel.Children.Add(rule);
            panel.Children.Add(box);
            return new BlockUIContainer(new Border
            {
                CornerRadius = new CornerRadius(Ui.RadiusControl + 2),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 4, 0, 12),
                Child = panel,
            }.Themed(Border.BackgroundProperty, "CodeBg").Themed(Border.BorderBrushProperty, "Border"));
        }

        /// <summary>
        /// Таблица ответа настоящей таблицей: заголовок тише данных, строки разделены тонкими линиями, числа по правому краю, если так указано.
        /// Широкая таблица прокручивается по горизонтали внутри своей карточки, а не растягивает беседу. Значок копирования (в виде TSV, вставляется в Excel)
        /// появляется при наведении и при работе с клавиатуры.
        /// </summary>
        private static BlockUIContainer TableBlock(MdBlock block)
        {
            var columns = block.Rows.Count == 0 ? 0 : block.Rows[0].Length;
            var grid = new Grid();
            for (var c = 0; c < columns; c++)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            for (var r = 0; r < block.Rows.Count; r++)
            {
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                for (var c = 0; c < columns; c++)
                {
                    var header = block.HasHeader && r == 0;
                    var cell = TableCell(block.Rows[r][c], header, c < block.Alignments.Length ? block.Alignments[c] : "left", last: r == block.Rows.Count - 1, reserveCorner: header && c == columns - 1);
                    Grid.SetRow(cell, r);
                    Grid.SetColumn(cell, c);
                    grid.Children.Add(cell);
                }
            }

            var scroll = new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = grid };
            var copy = new Button
            {
                Content = Icons.Create("copy", 14, "Muted"),
                Width = 26,
                Height = 26,
                Margin = new Thickness(0, 4, 4, 0),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Opacity = 0,
                ToolTip = UiKit.Tip(Loc.T("Копировать таблицу (вставляется в Excel)")),
            }.Styled("IconButton");
            AutomationProperties.SetName(copy, Loc.T("Копировать таблицу"));
            copy.Click += (s, e) =>
            {
                var tsv = string.Join("\n", block.Rows.Select(row => string.Join("\t", row)));
                if (Clipboard2.TrySetText(tsv))
                    copy.Content = Icons.Create("check", 14, "Success", 1.8);
            };
            var host = new Grid();
            host.Children.Add(scroll);
            host.Children.Add(copy);
            var card = new Border
            {
                CornerRadius = new CornerRadius(Ui.RadiusControl + 2),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 4, 0, 12),
                HorizontalAlignment = HorizontalAlignment.Left,
                Child = host,
            }.Themed(Border.BorderBrushProperty, "Border");
            card.Background = Brushes.Transparent;
            card.MouseEnter += (s, e) => copy.Opacity = 1;
            card.MouseLeave += (s, e) => copy.Opacity = card.IsKeyboardFocusWithin ? 1 : 0;
            card.IsKeyboardFocusWithinChanged += (s, e) => copy.Opacity = card.IsMouseOver || card.IsKeyboardFocusWithin ? 1 : 0;
            return new BlockUIContainer(card);
        }

        private static UIElement TableCell(string text, bool header, string align, bool last, bool reserveCorner)
        {
            var block = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 320, // ячейка шире не растёт: длинный текст переносится (максимум ширины нужен самому блоку, колонка Auto его не ограничит)
                FontSize = header ? Ui.Small : Ui.Body,
                LineHeight = 19,
                TextAlignment = align == "right" ? TextAlignment.Right : align == "center" ? TextAlignment.Center : TextAlignment.Left,
            };
            if (header)
                block.FontWeight = FontWeights.SemiBold;
            block.SetResourceReference(TextBlock.ForegroundProperty, header ? "Muted" : "Text");
            foreach (var inline in MarkdownLite.ParseInlines(text ?? ""))
            {
                switch (inline.Kind)
                {
                    case MdInlineKind.Bold:
                        block.Inlines.Add(new Run(inline.Text) { FontWeight = FontWeights.SemiBold });
                        break;
                    case MdInlineKind.Code:
                        block.Inlines.Add(new Run(inline.Text) { FontFamily = UiKit.Mono, FontSize = Ui.Code });
                        break;
                    case MdInlineKind.LineBreak:
                        block.Inlines.Add(new LineBreak());
                        break;
                    default:
                        block.Inlines.Add(new Run(inline.Text));
                        break;
                }
            }
            // У последнего заголовка справа запас под значок копирования, чтобы он не лёг на текст.
            var cell = new Border { Padding = new Thickness(12, 8, reserveCorner ? 36 : 12, 8), BorderThickness = new Thickness(0, 0, 0, last ? 0 : 1), Child = block };
            cell.SetResourceReference(Border.BorderBrushProperty, header ? "BorderStrong" : "Border");
            if (header)
                cell.SetResourceReference(Border.BackgroundProperty, "Surface");
            return cell;
        }

        private static Paragraph ToParagraph(MdBlock block)
        {
            var paragraph = new Paragraph { Margin = new Thickness(0, 0, 0, 10) };
            switch (block.Kind)
            {
                case MdBlockKind.Heading:
                    paragraph.FontWeight = FontWeights.SemiBold;
                    paragraph.FontSize = block.Number <= 1 ? Ui.Title : block.Number == 2 ? Ui.Heading : Ui.Message;
                    paragraph.LineHeight = double.NaN;
                    paragraph.Margin = new Thickness(0, block.Number <= 2 ? 14 : 10, 0, 6);
                    AddInlines(paragraph, block.Inlines);
                    break;
                case MdBlockKind.Bullet:
                    paragraph.Margin = new Thickness(22, 0, 0, 4);
                    paragraph.TextIndent = -14;
                    paragraph.Inlines.Add(Marker("•  "));
                    AddInlines(paragraph, block.Inlines);
                    break;
                case MdBlockKind.Numbered:
                    paragraph.Margin = new Thickness(22, 0, 0, 4);
                    paragraph.TextIndent = -20;
                    paragraph.Inlines.Add(Marker(block.Number + ".  "));
                    AddInlines(paragraph, block.Inlines);
                    break;
                case MdBlockKind.Preformatted:
                    paragraph.FontFamily = UiKit.Mono;
                    paragraph.FontSize = Ui.Code;
                    paragraph.SetResourceReference(TextElement.BackgroundProperty, "CodeBg");
                    paragraph.Padding = new Thickness(8, 6, 8, 6);
                    var lines = (block.Text ?? "").Split('\n');
                    for (var i = 0; i < lines.Length; i++)
                    {
                        if (i > 0)
                            paragraph.Inlines.Add(new LineBreak());
                        paragraph.Inlines.Add(new Run(lines[i]));
                    }
                    break;
                default:
                    AddInlines(paragraph, block.Inlines);
                    break;
            }
            return paragraph;
        }

        /// <summary>Маркер списка тише текста: пункты читаются по словам, а не по точкам.</summary>
        private static Run Marker(string text)
        {
            var run = new Run(text);
            run.SetResourceReference(TextElement.ForegroundProperty, "Faint");
            return run;
        }

        private static void AddInlines(Paragraph paragraph, IEnumerable<MdInline> inlines)
        {
            foreach (var inline in inlines)
            {
                switch (inline.Kind)
                {
                    case MdInlineKind.Bold:
                        paragraph.Inlines.Add(new Run(inline.Text) { FontWeight = FontWeights.SemiBold });
                        break;
                    case MdInlineKind.Code:
                        // Код в строке: цвет текста, а не акцента. Синий выглядел ссылкой, а ссылок в ответах нет.
                        var code = new Run(inline.Text) { FontFamily = UiKit.Mono, FontSize = Ui.Code + 0.5 };
                        code.SetResourceReference(TextElement.BackgroundProperty, "CodeBg");
                        code.SetResourceReference(TextElement.ForegroundProperty, "Text");
                        paragraph.Inlines.Add(code);
                        break;
                    case MdInlineKind.LineBreak:
                        paragraph.Inlines.Add(new LineBreak());
                        break;
                    default:
                        paragraph.Inlines.Add(new Run(inline.Text));
                        break;
                }
            }
        }
    }
}
