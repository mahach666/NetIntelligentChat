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
            var document = new FlowDocument { PagePadding = new Thickness(0), LineHeight = 22, FontFamily = UiKit.Font, FontSize = Ui.Message };
            foreach (var block in MarkdownLite.Parse(markdown))
            {
                if (block.Kind == MdBlockKind.Preformatted)
                    document.Blocks.Add(CodeBlock(block.Text ?? "", block.Language));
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
                Content = UiKit.IconWithText("copy", "Копировать", 13, Ui.Caption + 0.5),
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 2, 4, 2),
                Padding = new Thickness(7, 2, 8, 2),
            }.Styled("GhostButton");
            copy.Click += (s, e) =>
            {
                if (Clipboard2.TrySetText(text))
                    copy.Content = UiKit.IconWithText("check", "Скопировано", 13, Ui.Caption + 0.5, "Success");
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
