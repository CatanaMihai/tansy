using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using FontFamily = System.Windows.Media.FontFamily;
using Point = System.Windows.Point;

namespace Tansy.Windows.Services.Board;

// A letter, number or word on the board. IsMath is true for symbols someone may need explained.
internal sealed record BoardSymbol(string Text, string Place, string SurroundingText, Rect Bounds, bool IsMath)
{
    public string Describe() => $"\"{Text}\"{Place}{(SurroundingText == Text ? "" : $" in \"{SurroundingText}\"")}";
}

// Finds the single letter or word under the mouse, also inside formulas, tables and graphs.
internal static class BoardSymbolFinder
{
    private const int LongestSurroundingText = 140;

    private enum Level { Normal, Raised, Lowered }

    private sealed record Letter(string Text, Rect Bounds, bool IsMath, Level Level);

    public static BoardSymbol? FindAt(Visual root, Point point)
    {
        List<TextBlock> textBlocks = [];
        CollectTextBlocks(root, textBlocks);
        // The parts of a fraction are text blocks inside another one, and come after it.
        foreach (TextBlock textBlock in Enumerable.Reverse(textBlocks))
        {
            GeneralTransform toRoot = textBlock.TransformToAncestor(root);
            if (!toRoot.TransformBounds(new Rect(textBlock.RenderSize)).Contains(point))
            {
                continue;
            }

            List<Letter> letters = ReadLetters(textBlock);
            int index = FindNearest(letters, toRoot.Inverse.Transform(point));
            if (index >= 0)
            {
                (int start, int end) = FindWhole(letters, index);
                Rect bounds = letters[start].Bounds;
                for (int position = start + 1; position < end; position += 1)
                {
                    bounds.Union(letters[position].Bounds);
                }
                string text = Write(letters.GetRange(start, end - start));
                bool isMath = letters[index].IsMath ? text.Any(char.IsLetterOrDigit) : IsLoneSymbol(text);
                TextBlock whole = textBlocks.First(candidate => candidate == textBlock || candidate.IsAncestorOf(textBlock));
                return new BoardSymbol(text.TrimStart('^', '_').Trim('{', '}') is { Length: > 0 } small && letters[start].Level != Level.Normal ? small : text, DescribePlace(letters, start), Shorten(Write(ReadLetters(whole))), toRoot.TransformBounds(bounds), isMath);
            }
        }
        return null;
    }

    // Where a letter or word is written, such as "φ_1". Formulas come first, so that "t" is found
    // in y_t and not in "the".
    public static Rect? FindText(Visual root, string wantedText)
    {
        string wanted = Simplify(wantedText);
        List<TextBlock> textBlocks = [];
        CollectTextBlocks(root, textBlocks);
        if (wanted.Length == 0)
        {
            return null;
        }

        foreach (bool onlyMath in new[] { true, false })
        {
            foreach (TextBlock textBlock in textBlocks)
            {
                List<Letter> letters = ReadLetters(textBlock).Where(letter => !letter.Bounds.IsEmpty && (letter.IsMath || !onlyMath) && Simplify(letter.Text).Length > 0).ToList();
                string text = string.Concat(letters.Select(letter => Simplify(letter.Text)));
                int position = text.IndexOf(wanted, StringComparison.OrdinalIgnoreCase);
                if (position < 0)
                {
                    continue;
                }

                Rect bounds = Rect.Empty;
                int letterStart = 0;
                foreach (Letter letter in letters)
                {
                    int letterEnd = letterStart + Simplify(letter.Text).Length;
                    if (letterStart < position + wanted.Length && letterEnd > position)
                    {
                        bounds.Union(letter.Bounds);
                    }
                    letterStart = letterEnd;
                }
                return textBlock.TransformToAncestor(root).TransformBounds(bounds);
            }
        }
        return null;
    }

    // Leaves out everything that only says how a formula is laid out.
    private static string Simplify(string text) => string.Concat(text.Where(character =>
        !char.IsWhiteSpace(character) && character is not ('$' or '{' or '}' or '_' or '^' or '*' or '\u2060'))).Replace('−', '-');

    private static void CollectTextBlocks(DependencyObject parent, List<TextBlock> found)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index += 1)
        {
            DependencyObject child = VisualTreeHelper.GetChild(parent, index);
            if (child is TextBlock textBlock)
            {
                found.Add(textBlock);
            }
            CollectTextBlocks(child, found);
        }
    }

    // ── Reading what is written ───────────────────────────────────────

    private static List<Letter> ReadLetters(TextBlock textBlock)
    {
        List<Letter> letters = [];
        ReadInlines(textBlock.Inlines, textBlock.TryFindResource("MathFont") as FontFamily, letters);
        return letters;
    }

    private static void ReadInlines(InlineCollection inlines, FontFamily? mathFont, List<Letter> letters)
    {
        foreach (Inline inline in inlines)
        {
            switch (inline)
            {
                case Span span:
                    ReadInlines(span.Inlines, mathFont, letters);
                    break;
                case InlineUIContainer { Child: StackPanel { Orientation: System.Windows.Controls.Orientation.Horizontal } root }:
                    string content = string.Concat(root.Children.OfType<Border>().Select(part => part.Child).OfType<TextBlock>().Select(part => Write(ReadLetters(part))));
                    letters.Add(new Letter($"√{{{content}}}", Rect.Empty, IsMath: true, Level.Normal));
                    break;
                case InlineUIContainer { Child: StackPanel fraction }:
                    string parts = string.Join("/", fraction.Children.OfType<TextBlock>().Select(part => $"{{{Write(ReadLetters(part))}}}"));
                    letters.Add(new Letter(parts, Rect.Empty, IsMath: true, Level.Normal));
                    break;
                case Run run:
                    ReadRun(run, run.FontFamily.Equals(mathFont), letters);
                    break;
            }
        }
    }

    private static void ReadRun(Run run, bool isMath, List<Letter> letters)
    {
        Level level = run.BaselineAlignment switch
        {
            BaselineAlignment.Superscript => Level.Raised,
            BaselineAlignment.Subscript => Level.Lowered,
            _ => Level.Normal
        };
        int[] starts = StringInfo.ParseCombiningCharacters(run.Text);
        for (int index = 0; index < starts.Length; index += 1)
        {
            int end = index + 1 < starts.Length ? starts[index + 1] : run.Text.Length;
            Rect bounds = run.ContentStart.GetPositionAtOffset(starts[index])?.GetCharacterRect(LogicalDirection.Forward) ?? Rect.Empty;
            Rect endBounds = run.ContentStart.GetPositionAtOffset(end)?.GetCharacterRect(LogicalDirection.Backward) ?? Rect.Empty;
            // The end of a line can be reported at the start of the next one.
            if (!bounds.IsEmpty && !endBounds.IsEmpty && Math.Abs(endBounds.Top - bounds.Top) < 1)
            {
                bounds.Union(endBounds);
            }
            letters.Add(new Letter(run.Text[starts[index]..end], bounds, isMath, level));
        }
    }

    // The same way of writing formulas that Tansy uses for the board.
    private static string Write(IReadOnlyList<Letter> letters)
    {
        System.Text.StringBuilder text = new();
        for (int index = 0; index < letters.Count;)
        {
            int end = index;
            while (end < letters.Count && letters[end].Level == letters[index].Level)
            {
                end += 1;
            }
            string part = string.Concat(letters.Skip(index).Take(end - index).Select(letter => letter.Text)).Replace("\u2060", "");
            text.Append(letters[index].Level switch
            {
                Level.Raised => $"^{{{part}}}",
                Level.Lowered => $"_{{{part}}}",
                _ => part
            });
            index = end;
        }
        return text.ToString().Replace('\n', ' ').Trim();
    }

    // ── Choosing what is meant ────────────────────────────────────────

    private static int FindNearest(List<Letter> letters, Point point)
    {
        int nearest = -1;
        double smallestDistance = double.PositiveInfinity;
        for (int index = 0; index < letters.Count; index += 1)
        {
            Rect bounds = letters[index].Bounds;
            if (bounds.IsEmpty || string.IsNullOrWhiteSpace(letters[index].Text))
            {
                continue;
            }
            bounds.Inflate(2, 1);
            double distance = (BoardGeometry.CenterOf(bounds) - point).Length;
            if (bounds.Contains(point) && distance < smallestDistance)
            {
                nearest = index;
                smallestDistance = distance;
            }
        }
        return nearest;
    }

    // A symbol includes its small letters, and a number or word all of its characters.
    private static (int Start, int End) FindWhole(List<Letter> letters, int index)
    {
        Letter letter = letters[index];
        bool BelongsWith(Letter other) => other.Level == letter.Level && other.IsMath == letter.IsMath && !other.Bounds.IsEmpty && (letter.IsMath
            ? (IsNumberPart(letter) && IsNumberPart(other)) || (IsPlainLetter(letter) && IsPlainLetter(other))
            : IsWordPart(letter) && IsWordPart(other));

        int start = index;
        while (start > 0 && BelongsWith(letters[start - 1]))
        {
            start -= 1;
        }
        int end = index + 1;
        while (end < letters.Count && BelongsWith(letters[end]))
        {
            end += 1;
        }
        if (letter.IsMath && letter.Level == Level.Normal)
        {
            while (end < letters.Count && letters[end].IsMath && letters[end].Level != Level.Normal)
            {
                end += 1;
            }
        }
        return (start, end);
    }

    private static bool IsNumberPart(Letter letter) => letter.Text.All(character => char.IsDigit(character) || character is '.' or ',');

    private static bool IsPlainLetter(Letter letter) => letter.Text.Length == 1 && char.IsAsciiLetter(letter.Text[0]);

    private static bool IsWordPart(Letter letter) => letter.Text.Any(char.IsLetterOrDigit) || letter.Text is "'" or "’" or "-" or "." or "%";

    // A letter on its own, such as the t under a graph, is a symbol even outside a formula.
    private static bool IsLoneSymbol(string text) =>
        (text.Length == 1 && char.IsLetter(text[0]) && text is not ("a" or "A" or "I")) || text.Any(character => character is >= 'Α' and <= 'ω');

    private static string DescribePlace(List<Letter> letters, int start)
    {
        if (letters[start].Level == Level.Normal)
        {
            return "";
        }
        int owner = start - 1;
        while (owner >= 0 && letters[owner].Level != Level.Normal)
        {
            owner -= 1;
        }
        string place = letters[start].Level == Level.Raised ? "above" : "below";
        return owner < 0 ? "" : $", written small {place} \"{letters[owner].Text}\"";
    }

    private static string Shorten(string text) => text.Length > LongestSurroundingText ? $"{text[..LongestSurroundingText]}..." : text;
}
