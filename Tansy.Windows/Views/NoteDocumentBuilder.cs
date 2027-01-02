using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Tansy.Windows.Services.Notes;
using FontFamily = System.Windows.Media.FontFamily;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using RichTextBox = System.Windows.Controls.RichTextBox;

namespace Tansy.Windows.Views;

// Typesets a note. Every kind of information gets its own look, so the page can be scanned:
// headings by size, key terms by colour, and formulas, code and callouts by their own box.
public sealed partial class NoteDocumentBuilder(double scale)
{
    private bool hasMarkedTerms;
    private const double BodySize = 15;

    public FlowDocument Build(IReadOnlyList<NoteBlock> blocks)
    {
        hasMarkedTerms = blocks.Any(MarksTerms);
        FlowDocument document = CreateDocument();
        AddBlocks(document.Blocks, blocks);
        return document;
    }

    // Formulas, code, bold and highlights for text outside a note, such as on the board.
    public void AddText(InlineCollection target, string text) => AddInlines(target, text, highlightLeadIn: false, colourTerms: false);

    private static bool MarksTerms(NoteBlock block) => block switch
    {
        NoteParagraph paragraph => paragraph.Text.Contains("**", StringComparison.Ordinal),
        NoteList list => list.Items.Any(item => item.Text.Contains("**", StringComparison.Ordinal)),
        NoteCallout callout => callout.Blocks.Any(MarksTerms),
        _ => false
    };

    private FlowDocument CreateDocument()
    {
        FlowDocument document = new()
        {
            FontSize = BodySize * scale,
            LineHeight = BodySize * 1.55 * scale,
            PagePadding = new Thickness(0),
            TextAlignment = TextAlignment.Left,
            IsHyphenationEnabled = false,
            IsOptimalParagraphEnabled = false,
            ColumnWidth = double.PositiveInfinity
        };
        document.SetResourceReference(FlowDocument.FontFamilyProperty, "TextFont");
        document.SetResourceReference(FlowDocument.ForegroundProperty, "NoteBody");
        return document;
    }

    private void AddBlocks(BlockCollection target, IReadOnlyList<NoteBlock> blocks)
    {
        for (int index = 0; index < blocks.Count; index += 1)
        {
            bool isFirst = index == 0;
            bool isLast = index == blocks.Count - 1;
            bool followsHeading = !isFirst && blocks[index - 1] is NoteHeading;
            Block block = blocks[index] switch
            {
                NoteHeading heading => BuildHeading(heading, isFirst, followsHeading),
                NoteParagraph paragraph => BuildParagraph(paragraph.Text),
                NoteList list => BuildList(list.Items, 0),
                NoteCode code => BuildCode(code.Text),
                NoteFormula formula => BuildFormula(formula),
                NoteCallout callout => BuildCallout(callout),
                NoteTable table => BuildTable(table),
                _ => BuildDivider()
            };
            if (isLast)
            {
                block.Margin = block.Margin with { Bottom = 0 };
            }
            target.Add(block);
        }
    }

    // ── Text blocks ───────────────────────────────────────────────────

    private Paragraph BuildHeading(NoteHeading heading, bool isFirst, bool followsHeading)
    {
        bool isSection = heading.Level == 1;
        Paragraph paragraph = new()
        {
            FontSize = (isSection ? 22 : 16.5) * scale,
            LineHeight = (isSection ? 29 : 23) * scale,
            FontWeight = isSection ? FontWeights.Bold : FontWeights.SemiBold,
            Margin = Space(isFirst ? 0 : followsHeading ? 6 : isSection ? 30 : 22, isSection ? 10 : 6),
            KeepWithNext = true
        };
        paragraph.SetResourceReference(TextElement.FontFamilyProperty, "DisplayFont");
        paragraph.SetResourceReference(TextElement.ForegroundProperty, isSection ? "NoteHeading" : "NoteSubheading");
        AddInlines(paragraph.Inlines, heading.Text, highlightLeadIn: false, colourTerms: false);
        return paragraph;
    }

    private Paragraph BuildParagraph(string text)
    {
        Paragraph paragraph = new() { Margin = Space(0, 13) };
        AddInlines(paragraph.Inlines, text, highlightLeadIn: true);
        return paragraph;
    }

    private List BuildList(IReadOnlyList<NoteListItem> items, int level)
    {
        bool isNumbered = items[0].Number is not null;
        List list = new()
        {
            MarkerStyle = isNumbered ? TextMarkerStyle.Decimal : level == 0 ? TextMarkerStyle.Disc : TextMarkerStyle.Circle,
            StartIndex = Math.Max(1, items[0].Number ?? 1),
            Margin = Space(level == 0 ? 0 : 6, level == 0 ? 14 : 0),
            Padding = new Thickness((isNumbered ? 26 : 20) * scale, 0, 0, 0),
            MarkerOffset = 8 * scale
        };

        for (int index = 0; index < items.Count; index += 1)
        {
            Paragraph paragraph = new() { Margin = new Thickness(0) };
            // The marker takes the item's colour, and the text keeps the normal one.
            paragraph.SetResourceReference(TextElement.ForegroundProperty, "NoteBody");
            paragraph.FontWeight = FontWeights.Normal;
            AddInlines(paragraph.Inlines, items[index].Text, highlightLeadIn: true);

            ListItem listItem = new(paragraph) { Margin = Space(0, 7), FontWeight = FontWeights.SemiBold };
            listItem.SetResourceReference(TextElement.ForegroundProperty, "AccentLabel");

            List<NoteListItem> children = items.Skip(index + 1).TakeWhile(item => item.Level > items[index].Level).ToList();
            if (children.Count > 0)
            {
                listItem.Blocks.Add(BuildList(children, level + 1));
                index += children.Count;
            }
            list.ListItems.Add(listItem);
        }
        return list;
    }

    // ── Boxes ─────────────────────────────────────────────────────────

    private BlockUIContainer BuildCode(string code)
    {
        TextBlock text = new() { TextWrapping = TextWrapping.Wrap, FontSize = 13.5 * scale, LineHeight = 21 * scale };
        text.SetResourceReference(TextBlock.FontFamilyProperty, "CodeFont");
        text.SetResourceReference(TextBlock.ForegroundProperty, "CodeLabel");
        int position = 0;
        foreach (Match token in CodeTokenPattern().Matches(code))
        {
            text.Inlines.Add(new Run(code[position..token.Index]));
            Run run = new(token.Value);
            run.SetResourceReference(TextElement.ForegroundProperty,
                token.Groups["comment"].Success ? "CodeComment"
                : token.Groups["string"].Success ? "CodeString"
                : token.Groups["number"].Success ? "CodeNumber"
                : "CodeKeyword");
            text.Inlines.Add(run);
            position = token.Index + token.Length;
        }
        text.Inlines.Add(new Run(code[position..]));

        return WrapInBox(text, "CodeBackground", new Thickness(16, 13, 16, 13));
    }

    private BlockUIContainer BuildFormula(NoteFormula formula)
    {
        StackPanel lines = new() { HorizontalAlignment = formula.Lines.Count == 1 ? HorizontalAlignment.Center : HorizontalAlignment.Left };
        foreach (string line in formula.Lines)
        {
            TextBlock text = new() { FontSize = 18 * scale, LineHeight = double.NaN, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 3) };
            text.SetResourceReference(TextBlock.FontFamilyProperty, "MathFont");
            text.SetResourceReference(TextBlock.ForegroundProperty, "NoteHeading");
            AddMath(text.Inlines, line, 18 * scale);
            lines.Children.Add(text);
        }
        return WrapInBox(lines, "FormulaBackground", new Thickness(18, 12, 18, 12));
    }

    private BlockUIContainer BuildCallout(NoteCallout callout)
    {
        (string colour, string icon) = callout.Kind switch
        {
            NoteCalloutKind.Definition => ("Purple", "\uE82D"),
            NoteCalloutKind.Example => ("Green", "\uE8FD"),
            NoteCalloutKind.Warning => ("Orange", "\uE7BA"),
            NoteCalloutKind.Tip => ("Blue", "\uE946"),
            NoteCalloutKind.TryIt => ("Purple", "\uE70F"),
            _ => ("Blue", "\uEA80")
        };

        TextBlock glyph = new() { Text = icon, LineHeight = double.NaN, FontSize = 15 * scale, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        glyph.SetResourceReference(TextBlock.FontFamilyProperty, "IconFont");
        glyph.SetResourceReference(TextBlock.ForegroundProperty, $"{colour}Label");

        TextBlock title = new() { LineHeight = double.NaN, FontSize = 14 * scale, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        title.SetResourceReference(TextBlock.FontFamilyProperty, "TextFont");
        title.SetResourceReference(TextBlock.ForegroundProperty, $"{colour}Label");
        string label = NoteMarkup.TitleOf(callout.Kind);
        AddInlines(title.Inlines, callout.Title.Length == 0 ? label
            : callout.Title.StartsWith(label, StringComparison.OrdinalIgnoreCase) ? callout.Title
            : $"{label}: {callout.Title}", highlightLeadIn: false, colourTerms: false);

        DockPanel header = new() { Margin = new Thickness(0, 0, 0, 7 * scale) };
        DockPanel.SetDock(glyph, Dock.Left);
        header.Children.Add(glyph);
        header.Children.Add(title);

        FlowDocument body = CreateDocument();
        AddBlocks(body.Blocks, callout.Blocks);
        RichTextBox bodyBox = new()
        {
            Document = body,
            IsReadOnly = true,
            IsTabStop = false,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(0),
            Background = System.Windows.Media.Brushes.Transparent,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            // RichTextBox keeps a 5 pixel gutter of its own on each side.
            Margin = new Thickness(-5, 0, -5, 0)
        };
        bodyBox.SetResourceReference(System.Windows.Controls.Primitives.TextBoxBase.SelectionBrushProperty, "TextSelection");
        PassWheelToParent(bodyBox);

        StackPanel content = new();
        content.Children.Add(header);
        content.Children.Add(bodyBox);
        return WrapInBox(content, $"{colour}Tint", new Thickness(16, 13, 16, 14));
    }

    private BlockUIContainer WrapInBox(UIElement content, string background, Thickness padding)
    {
        Border box = new() { CornerRadius = new CornerRadius(12), Padding = padding, Child = content };
        box.SetResourceReference(Border.BackgroundProperty, background);
        return new BlockUIContainer(box) { Margin = Space(4, 17) };
    }

    private Table BuildTable(NoteTable table)
    {
        Table result = new() { CellSpacing = 0, Margin = Space(4, 17), BorderThickness = new Thickness(0, 1, 0, 0) };
        result.SetResourceReference(Block.BorderBrushProperty, "Separator");
        int columnCount = Math.Max(table.Header.Count, table.Rows.Count == 0 ? 0 : table.Rows.Max(row => row.Count));

        // Wider columns go to the cells with more to say.
        for (int column = 0; column < columnCount; column += 1)
        {
            int longest = table.Rows.Append(table.Header).Max(row => column < row.Count ? row[column].Length : 0);
            result.Columns.Add(new TableColumn { Width = new GridLength(Math.Clamp(longest, 8, 40), GridUnitType.Star) });
        }

        TableRowGroup group = new();
        group.Rows.Add(BuildRow(table.Header, columnCount, isHeader: true));
        foreach (IReadOnlyList<string> row in table.Rows)
        {
            group.Rows.Add(BuildRow(row, columnCount, isHeader: false));
        }
        result.RowGroups.Add(group);
        return result;
    }

    private TableRow BuildRow(IReadOnlyList<string> cells, int columnCount, bool isHeader)
    {
        TableRow row = new();
        if (isHeader)
        {
            row.SetResourceReference(TextElement.BackgroundProperty, "TableHeader");
        }
        for (int column = 0; column < columnCount; column += 1)
        {
            Paragraph paragraph = new() { Margin = new Thickness(0), FontSize = 14 * scale, LineHeight = 21 * scale };
            if (isHeader)
            {
                paragraph.FontWeight = FontWeights.SemiBold;
                paragraph.SetResourceReference(TextElement.ForegroundProperty, "NoteHeading");
            }
            AddInlines(paragraph.Inlines, column < cells.Count ? cells[column] : "", highlightLeadIn: false, colourTerms: !isHeader);
            TableCell cell = new(paragraph) { Padding = new Thickness(12, 9, 12, 9), BorderThickness = new Thickness(0, 0, 0, 1) };
            cell.SetResourceReference(TableCell.BorderBrushProperty, "Separator");
            row.Cells.Add(cell);
        }
        return row;
    }

    private BlockUIContainer BuildDivider()
    {
        Border line = new() { Height = 1 };
        line.SetResourceReference(Border.BackgroundProperty, "Separator");
        return new BlockUIContainer(line) { Margin = Space(12, 22) };
    }

    // ── Text inside a line ────────────────────────────────────────────

    private void AddInlines(InlineCollection target, string text, bool highlightLeadIn, bool colourTerms = true)
    {
        string[] lines = text.Split('\n');
        for (int index = 0; index < lines.Length; index += 1)
        {
            if (index > 0)
            {
                target.Add(new LineBreak());
            }

            string line = lines[index];
            // "Prior: what you believed before" reads best with the term picked out,
            // unless the note already says which terms matter.
            Match leadIn = highlightLeadIn && !hasMarkedTerms ? LeadInPattern().Match(line) : Match.Empty;
            if (leadIn.Success)
            {
                AddStyledSpan(target, leadIn.Groups[1].Value, colourTerms);
                line = line[leadIn.Groups[1].Length..];
            }
            AddMarkedText(target, line, colourTerms);
        }
    }

    private void AddMarkedText(InlineCollection target, string text, bool colourTerms)
    {
        int position = 0;
        foreach (Match match in NoteMarkup.InlinePattern().Matches(text))
        {
            target.Add(new Run(text[position..match.Index]));
            position = match.Index + match.Length;

            if (match.Groups["code"].Success)
            {
                Run code = new($"\u2009{match.Groups["code"].Value}\u2009") { FontSize = 13.5 * scale };
                code.SetResourceReference(TextElement.FontFamilyProperty, "CodeFont");
                code.SetResourceReference(TextElement.BackgroundProperty, "CodeBackground");
                code.SetResourceReference(TextElement.ForegroundProperty, "CodeKeyword");
                target.Add(code);
            }
            else if (match.Groups["bold"].Success)
            {
                AddStyledSpan(target, match.Groups["bold"].Value, colourTerms);
            }
            else if (match.Groups["mark"].Success)
            {
                Span mark = new();
                mark.SetResourceReference(TextElement.BackgroundProperty, "HighlightBackground");
                mark.SetResourceReference(TextElement.ForegroundProperty, "HighlightLabel");
                AddMarkedText(mark.Inlines, match.Groups["mark"].Value, colourTerms: false);
                target.Add(mark);
            }
            else if (match.Groups["math"].Success)
            {
                Span math = new() { FontSize = 16 * scale };
                math.SetResourceReference(TextElement.FontFamilyProperty, "MathFont");
                AddMath(math.Inlines, match.Groups["math"].Value, 16 * scale);
                target.Add(math);
            }
            else if (match.Groups["italic"].Success)
            {
                Italic italic = new();
                AddMarkedText(italic.Inlines, match.Groups["italic"].Value, colourTerms);
                target.Add(italic);
            }
            else
            {
                target.Add(new Run(match.Groups["link"].Value));
            }
        }
        target.Add(new Run(text[position..]));
    }

    private void AddStyledSpan(InlineCollection target, string text, bool colourTerms)
    {
        Span term = new() { FontWeight = FontWeights.SemiBold };
        if (colourTerms)
        {
            term.SetResourceReference(TextElement.ForegroundProperty, "NoteTerm");
        }
        AddMarkedText(term.Inlines, text, colourTerms: false);
        target.Add(term);
    }

    // ── Maths ─────────────────────────────────────────────────────────

    private static void AddMath(InlineCollection target, string formula, double size)
    {
        // The invisible joiner keeps "P(A)" on one line.
        string text = NoteMarkup.NormalizeMath(formula).Replace("(", "\u2060(");
        int position = 0;
        while (MathLayout.FindNext(text, position) is { } part)
        {
            AddScripts(target, text[position..part.Index], size);
            StackPanel built = part.Kind == MathPartKind.Root ? BuildRoot(part.Top, size) : BuildFraction(part.Top, part.Bottom, size);
            target.Add(new InlineUIContainer(built) { BaselineAlignment = BaselineAlignment.Center });
            position = part.Index + part.Length;
        }
        AddScripts(target, text[position..], size);
    }

    private static StackPanel BuildFraction(string top, string bottom, double size)
    {
        Border bar = new() { Height = Math.Max(1, Math.Round(size / 15)), Margin = new Thickness(0, 1, 0, 2) };
        bar.SetBinding(Border.BackgroundProperty, TextColorOf(bar));
        StackPanel fraction = new() { Orientation = Orientation.Vertical, Margin = new Thickness(3, 3, 3, 3), VerticalAlignment = VerticalAlignment.Center };
        fraction.Children.Add(BuildMathPart(top, size * 0.92));
        fraction.Children.Add(bar);
        fraction.Children.Add(BuildMathPart(bottom, size * 0.92));
        return fraction;
    }

    private static StackPanel BuildRoot(string content, double size)
    {
        double thickness = Math.Max(1, size / 15);
        // Drawn, because the sign has to be as tall as what stands under it. The letter below it is
        // not seen, but lets the sign be pointed at like any other symbol.
        System.Windows.Shapes.Path sign = new()
        {
            Data = Geometry.Parse("M 0,6.2 L 1.6,5.4 L 4.2,10 L 8,0"),
            Stretch = Stretch.Fill,
            StrokeThickness = thickness,
            StrokeLineJoin = PenLineJoin.Round
        };
        sign.SetBinding(System.Windows.Shapes.Shape.StrokeProperty, TextColorOf(sign));
        TextBlock letter = new() { Text = "√", FontSize = size, Foreground = System.Windows.Media.Brushes.Transparent, VerticalAlignment = VerticalAlignment.Center };
        letter.SetResourceReference(TextBlock.FontFamilyProperty, "MathFont");
        Grid signArea = new() { Width = size * 0.6, Children = { letter, sign } };

        Border line = new() { BorderThickness = new Thickness(0, thickness, 0, 0), Margin = new Thickness(-thickness / 2, 0, 0, 0), Child = BuildMathPart(content, size) };
        line.SetBinding(Border.BorderBrushProperty, TextColorOf(line));
        return new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(1, 2, 3, 2), Children = { signArea, line } };
    }

    private static TextBlock BuildMathPart(string part, double size)
    {
        TextBlock text = new() { FontSize = size, LineHeight = double.NaN, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(5, 0, 5, 0) };
        text.SetResourceReference(TextBlock.FontFamilyProperty, "MathFont");
        AddMath(text.Inlines, part.Trim(), size);
        return text;
    }

    // Lines in a formula have the colour of its letters.
    private static System.Windows.Data.Binding TextColorOf(FrameworkElement element) =>
        new() { Source = element, Path = new PropertyPath(TextElement.ForegroundProperty) };

    private static void AddScripts(InlineCollection target, string text, double size)
    {
        int position = 0;
        foreach (Match script in ScriptPattern().Matches(text))
        {
            target.Add(new Run(text[position..script.Index]));
            string value = script.Groups["long"].Success ? script.Groups["long"].Value : script.Groups["short"].Value;
            target.Add(new Run(value)
            {
                FontSize = size * 0.7,
                BaselineAlignment = script.Value[0] == '^' ? BaselineAlignment.Superscript : BaselineAlignment.Subscript
            });
            position = script.Index + script.Length;
        }
        target.Add(new Run(text[position..]));
    }

    // ── Helpers ───────────────────────────────────────────────────────

    private Thickness Space(double top, double bottom) => new(0, top * scale, 0, bottom * scale);

    // Boxes inside the note would otherwise swallow the wheel and stop the page scrolling.
    private static void PassWheelToParent(UIElement element)
    {
        element.PreviewMouseWheel += (_, wheel) =>
        {
            if (VisualTreeHelper.GetParent(element) is UIElement parent)
            {
                wheel.Handled = true;
                parent.RaiseEvent(new MouseWheelEventArgs(wheel.MouseDevice, wheel.Timestamp, wheel.Delta) { RoutedEvent = UIElement.MouseWheelEvent, Source = element });
            }
        };
    }

    [GeneratedRegex(@"^((?:[\p{L}\p{N}][^.:!?=\n]{0,38}):)(?=\s)")]
    private static partial Regex LeadInPattern();

    [GeneratedRegex(@"(?:\^|(?<![A-Za-z_]{2})_(?!\p{L}{2}))(?:\{(?<long>[^{}]+)\}|(?<short>[+\-−]?(?:\d+|\p{L})))")]
    private static partial Regex ScriptPattern();

    [GeneratedRegex(@"(?<comment>(?<![\w'""])#[^\n]*|//[^\n]*|--\s[^\n]*)|(?<string>""[^""\n]*""|'[^'\n]*')|(?<number>\b\d+(?:\.\d+)?\b)|(?<keyword>\b(?:def|return|lambda|class|import|from|as|for|while|in|not|and|or|is|if|elif|else|try|except|finally|raise|with|yield|pass|break|continue|global|None|True|False|const|let|var|function|new|public|private|static|void|int|string|bool|true|false|null|await|async|SELECT|FROM|WHERE|JOIN|ON|GROUP|ORDER|BY|AS)\b)")]
    private static partial Regex CodeTokenPattern();
}
