using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using NetIntelligentChat.Core.Chat;

namespace NetIntelligentChat.Wpf
{
    /// <summary>Превращает разобранную разметку ответа в документ WPF. Документ только читается и выделяется, ссылок и картинок в нём нет.</summary>
    internal static class FlowRenderer
    {
        public static FlowDocument Render(string markdown)
        {
            var document = new FlowDocument { PagePadding = new Thickness(0), LineHeight = 22, FontFamily = UiKit.Font, FontSize = 14 };
            foreach (var block in MarkdownLite.Parse(markdown))
            {
                if (block.Kind == MdBlockKind.Preformatted)
                    document.Blocks.Add(CodeBlock(block.Text ?? ""));
                else
                    document.Blocks.Add(ToParagraph(block));
            }
            if (document.Blocks.Count == 0)
                document.Blocks.Add(new Paragraph());
            return document;
        }

        /// <summary>Блок кода или таблицы: моноширинный текст в карточке с кнопкой «Копировать» (нужен RichTextBox с IsDocumentEnabled).</summary>
        private static BlockUIContainer CodeBlock(string text)
        {
            var box = new TextBox
            {
                Text = text,
                IsReadOnly = true,
                FontFamily = UiKit.Mono,
                FontSize = 12.5,
                TextWrapping = TextWrapping.NoWrap,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = new Thickness(14, 0, 14, 12),
            }.Styled("BareTextBox");

            var copy = new Button
            {
                Content = UiKit.IconWithText("copy", "Копировать", 13, 11.5),
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 4, 6, 2),
                Padding = new Thickness(7, 2, 8, 2),
            }.Styled("GhostButton");
            copy.Click += (s, e) =>
            {
                if (Clipboard2.TrySetText(text))
                    copy.Content = UiKit.IconWithText("check", "Скопировано", 13, 11.5, "Success");
            };

            var panel = new DockPanel();
            DockPanel.SetDock(copy, Dock.Top);
            panel.Children.Add(copy);
            panel.Children.Add(box);
            return new BlockUIContainer(new Border
            {
                CornerRadius = new CornerRadius(10),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 4, 0, 10),
                Child = panel,
            }.Themed(Border.BackgroundProperty, "CodeBg").Themed(Border.BorderBrushProperty, "Border"));
        }

        private static Paragraph ToParagraph(MdBlock block)
        {
            var paragraph = new Paragraph { Margin = new Thickness(0, 0, 0, 8) };
            switch (block.Kind)
            {
                case MdBlockKind.Heading:
                    paragraph.FontWeight = FontWeights.SemiBold;
                    paragraph.FontSize = block.Number <= 1 ? 20 : block.Number == 2 ? 17 : 15;
                    paragraph.LineHeight = double.NaN;
                    paragraph.Margin = new Thickness(0, 10, 0, 6);
                    AddInlines(paragraph, block.Inlines);
                    break;
                case MdBlockKind.Bullet:
                    paragraph.Margin = new Thickness(22, 0, 0, 3);
                    paragraph.TextIndent = -14;
                    paragraph.Inlines.Add(new Run("•  "));
                    AddInlines(paragraph, block.Inlines);
                    break;
                case MdBlockKind.Numbered:
                    paragraph.Margin = new Thickness(22, 0, 0, 3);
                    paragraph.TextIndent = -18;
                    paragraph.Inlines.Add(new Run(block.Number + ".  "));
                    AddInlines(paragraph, block.Inlines);
                    break;
                case MdBlockKind.Preformatted:
                    paragraph.FontFamily = UiKit.Mono;
                    paragraph.FontSize = 12.5;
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
                        var code = new Run(inline.Text) { FontFamily = UiKit.Mono, FontSize = 13 };
                        code.SetResourceReference(TextElement.BackgroundProperty, "CodeBg");
                        code.SetResourceReference(TextElement.ForegroundProperty, "Accent");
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
