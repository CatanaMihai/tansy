using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Tansy.Windows.Services.Notes;

public enum NoteCalloutKind { KeyIdea, Definition, Example, Warning, Tip, TryIt }

public abstract record NoteBlock;
public sealed record NoteHeading(int Level, string Text) : NoteBlock;
public sealed record NoteParagraph(string Text) : NoteBlock;
public sealed record NoteListItem(string Text, int Level, int? Number);
public sealed record NoteList(IReadOnlyList<NoteListItem> Items) : NoteBlock;
public sealed record NoteCode(string Text) : NoteBlock;
public sealed record NoteFormula(IReadOnlyList<string> Lines) : NoteBlock;
public sealed record NoteCallout(NoteCalloutKind Kind, string Title, IReadOnlyList<NoteBlock> Blocks) : NoteBlock;
public sealed record NoteTable(IReadOnlyList<string> Header, IReadOnlyList<IReadOnlyList<string>> Rows) : NoteBlock;
public sealed record NoteDivider : NoteBlock;

// Reads a note's text into blocks the reader can give different sizes and colours. Claude writes a
// small Markdown dialect, but older notes and other planners produce plain text, so headings,
// formulas and code are also recognised from how plain lines look.
public static partial class NoteMarkup
{
    // Tells the model how to write a note that this class can read.
    public const string WritingGuide = """
        The note window typesets this small markup, so the page can be scanned and understood at a glance:
        - "# " starts a main section, and "## " a smaller heading. A short note needs neither.
        - "- " and "1. " make lists. Indent by two spaces for a point under a point.
        - **bold** colours a key term. Use it where the term is introduced or defined, not for whole sentences. ==highlight== marks the few words worth remembering, at most one or two in a section.
        - Formulas on their own go between $$ and $$, and short ones inside a sentence between $ and $. Write them with Unicode symbols, x^2, x_1 and x^{n+1}. Write a fraction as {top}/{bottom}, which is shown stacked. Never use LaTeX commands or backslashes.
        - Code goes between ``` lines, with the language after the first, and short code inside a sentence between backticks.
        - A box starts with one of these on its own line, and every line in it starts with "> ": "> [!KEY]" for the main idea, "> [!DEFINITION]", "> [!EXAMPLE] Name of it", "> [!WARNING]" for a common mistake, "> [!TIP]", "> [!TRY]" for a question to practise.
        - Compare things in a table: "| Idea | Meaning |", then "|---|---|", then the rows. Two to four columns, with short cells.
        Lead with the idea in a sentence or two, then the detail. Keep paragraphs to three lines, put a blank line between blocks, and use a box or table only where it helps. Do not repeat the title as a heading.
        """;

    public static IReadOnlyList<NoteBlock> Parse(string content)
    {
        string[] lines = content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        return ParseLines(lines, UsesMarkup(lines));
    }

    public static string ToPlainText(string content)
    {
        StringBuilder text = new();
        AppendPlainText(text, Parse(content));
        return text.ToString().Trim();
    }

    // ── Blocks ────────────────────────────────────────────────────────

    private static List<NoteBlock> ParseLines(IReadOnlyList<string> lines, bool usesMarkup)
    {
        List<NoteBlock> blocks = [];
        List<string> paragraph = [];

        void EndParagraph()
        {
            if (paragraph.Count > 0)
            {
                blocks.Add(new NoteParagraph(string.Join('\n', paragraph)));
                paragraph.Clear();
            }
        }

        int index = 0;
        while (index < lines.Count)
        {
            string line = lines[index].TrimEnd();
            string trimmed = line.Trim();

            if (trimmed.Length == 0)
            {
                EndParagraph();
                index += 1;
                continue;
            }

            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                EndParagraph();
                List<string> code = [];
                for (index += 1; index < lines.Count && !lines[index].Trim().StartsWith("```", StringComparison.Ordinal); index += 1)
                {
                    code.Add(lines[index].TrimEnd());
                }
                index += 1;
                AddIfPresent(blocks, code);
                continue;
            }

            if (trimmed.StartsWith("$$", StringComparison.Ordinal))
            {
                EndParagraph();
                List<string> formula = [];
                string first = trimmed[2..];
                bool isClosed = first.EndsWith("$$", StringComparison.Ordinal);
                formula.Add(isClosed ? first[..^2] : first);
                index += 1;
                while (!isClosed && index < lines.Count)
                {
                    string next = lines[index].Trim();
                    isClosed = next.EndsWith("$$", StringComparison.Ordinal);
                    formula.Add(isClosed ? next[..^2] : next);
                    index += 1;
                }
                List<string> formulaLines = formula.Select(item => item.Trim()).Where(item => item.Length > 0).ToList();
                if (formulaLines.Count > 0)
                {
                    blocks.Add(new NoteFormula(formulaLines));
                }
                continue;
            }

            if (trimmed.StartsWith('>'))
            {
                EndParagraph();
                List<string> quoted = [];
                for (; index < lines.Count && lines[index].TrimStart().StartsWith('>'); index += 1)
                {
                    // Two callouts written back to back are separate boxes.
                    string quotedLine = QuotePrefixPattern().Replace(lines[index], "");
                    if (quoted.Count > 0 && CalloutPattern().IsMatch(quotedLine))
                    {
                        break;
                    }
                    quoted.Add(quotedLine);
                }
                blocks.Add(BuildCallout(quoted));
                continue;
            }

            if (trimmed.StartsWith('|') && index + 1 < lines.Count && TableRulePattern().IsMatch(lines[index + 1]))
            {
                EndParagraph();
                IReadOnlyList<string> header = SplitRow(trimmed);
                List<IReadOnlyList<string>> rows = [];
                for (index += 2; index < lines.Count && lines[index].Trim().StartsWith('|'); index += 1)
                {
                    rows.Add(SplitRow(lines[index].Trim()));
                }
                blocks.Add(new NoteTable(header, rows));
                continue;
            }

            if (DividerPattern().IsMatch(trimmed))
            {
                EndParagraph();
                blocks.Add(new NoteDivider());
                index += 1;
                continue;
            }

            Match heading = HeadingPattern().Match(trimmed);
            if (heading.Success && (usesMarkup || !HasCodeNearby(lines, index)))
            {
                EndParagraph();
                blocks.Add(new NoteHeading(Math.Min(heading.Groups[1].Length, 2), heading.Groups[2].Value.TrimEnd('#', ' ')));
                index += 1;
                continue;
            }

            if (trimmed.StartsWith('⚠'))
            {
                EndParagraph();
                List<string> warning = [trimmed.TrimStart('⚠', '\uFE0F', ' ')];
                for (index += 1; index < lines.Count && lines[index].Trim().Length > 0; index += 1)
                {
                    warning.Add(lines[index]);
                }
                blocks.Add(new NoteCallout(NoteCalloutKind.Warning, "", ParseLines(warning, usesMarkup)));
                continue;
            }

            if (ListItemPattern().IsMatch(line))
            {
                EndParagraph();
                blocks.Add(ReadList(lines, ref index));
                continue;
            }

            if (!usesMarkup)
            {
                if (LooksLikeCode(line))
                {
                    EndParagraph();
                    List<string> code = [];
                    for (; index < lines.Count && (LooksLikeCode(lines[index]) || lines[index].TrimStart().StartsWith("# ", StringComparison.Ordinal) || IsBlankInsideCode(lines, index)); index += 1)
                    {
                        code.Add(lines[index].TrimEnd());
                    }
                    AddIfPresent(blocks, code);
                    continue;
                }

                if (LooksLikeCapitalsHeading(trimmed))
                {
                    EndParagraph();
                    blocks.Add(new NoteHeading(1, SoftenCapitals(trimmed.TrimEnd(':'))));
                    index += 1;
                    continue;
                }

                if (trimmed.EndsWith(':') && trimmed.Length < 64 && !trimmed.Contains(". ", StringComparison.Ordinal))
                {
                    EndParagraph();
                    blocks.Add(new NoteHeading(2, trimmed.TrimEnd(':')));
                    index += 1;
                    continue;
                }

                if (LooksLikeFormula(trimmed))
                {
                    EndParagraph();
                    List<string> formula = [];
                    for (; index < lines.Count && LooksLikeFormula(lines[index].Trim()); index += 1)
                    {
                        formula.Add(lines[index].Trim());
                    }
                    blocks.Add(new NoteFormula(formula));
                    continue;
                }
            }

            paragraph.Add(trimmed);
            index += 1;
        }

        EndParagraph();
        return blocks;
    }

    private static NoteList ReadList(IReadOnlyList<string> lines, ref int index)
    {
        List<NoteListItem> items = [];
        for (; index < lines.Count; index += 1)
        {
            Match match = ListItemPattern().Match(lines[index].TrimEnd());
            if (match.Success)
            {
                int level = Math.Min(match.Groups[1].Value.Replace("\t", "  ").Length / 2, 2);
                level = Math.Min(level, items.Count == 0 ? 0 : items[^1].Level + 1);
                int? number = int.TryParse(match.Groups[2].Value.TrimEnd('.', ')'), out int parsed) ? parsed : null;
                string text = CheckBoxPattern().Replace(match.Groups[3].Value, box => box.Value.Contains('x', StringComparison.OrdinalIgnoreCase) ? "☑ " : "☐ ");
                items.Add(new NoteListItem(text, level, number));
            }
            else if (lines[index].Trim().Length > 0 && lines[index].StartsWith("  ", StringComparison.Ordinal) && items.Count > 0
                && !lines[index].Trim().StartsWith("```", StringComparison.Ordinal) && !lines[index].Trim().StartsWith("$$", StringComparison.Ordinal))
            {
                items[^1] = items[^1] with { Text = $"{items[^1].Text}\n{lines[index].Trim()}" };
            }
            else if (lines[index].Trim().Length == 0 && index + 1 < lines.Count && ListItemPattern().IsMatch(lines[index + 1]))
            {
                continue;
            }
            else
            {
                break;
            }
        }
        return new NoteList(items);
    }

    private static NoteCallout BuildCallout(List<string> quoted)
    {
        Match tag = CalloutPattern().Match(quoted[0]);
        NoteCalloutKind kind = tag.Success
            ? tag.Groups[1].Value.ToUpperInvariant() switch
            {
                "DEFINITION" => NoteCalloutKind.Definition,
                "EXAMPLE" => NoteCalloutKind.Example,
                "WARNING" or "CAUTION" or "MISTAKE" => NoteCalloutKind.Warning,
                "TIP" => NoteCalloutKind.Tip,
                "TRY" or "PRACTICE" or "QUESTION" => NoteCalloutKind.TryIt,
                _ => NoteCalloutKind.KeyIdea
            }
            : NoteCalloutKind.KeyIdea;

        string title = "";
        List<string> body = quoted;
        if (tag.Success)
        {
            string rest = tag.Groups[2].Value.Trim();
            body = quoted.Skip(1).ToList();
            if (body.Any(line => line.Trim().Length > 0))
            {
                title = rest;
            }
            else
            {
                body = [rest];
            }
        }

        return new NoteCallout(kind, title, ParseLines(body, usesMarkup: true));
    }

    private static List<string> SplitRow(string line) =>
        TableCellPattern().Split(line.Trim().Trim('|')).Select(cell => cell.Replace("\\|", "|").Trim()).ToList();

    private static void AddIfPresent(List<NoteBlock> blocks, List<string> code)
    {
        string text = string.Join('\n', code).Trim('\n');
        if (text.Trim().Length > 0)
        {
            blocks.Add(new NoteCode(text));
        }
    }

    // ── Recognising plain text ────────────────────────────────────────

    private static bool UsesMarkup(IReadOnlyList<string> lines)
    {
        bool hasTopHeading = false;
        bool hasCode = false;
        foreach (string line in lines)
        {
            string trimmed = line.Trim();
            if (trimmed.StartsWith("```", StringComparison.Ordinal) || trimmed.StartsWith("$$", StringComparison.Ordinal)
                || trimmed.StartsWith("## ", StringComparison.Ordinal) || trimmed.StartsWith("> ", StringComparison.Ordinal)
                || BoldPattern().IsMatch(trimmed) || TableRulePattern().IsMatch(trimmed))
            {
                return true;
            }
            hasTopHeading |= trimmed.StartsWith("# ", StringComparison.Ordinal);
            hasCode |= LooksLikeCode(line);
        }
        return hasTopHeading && !hasCode;
    }

    private static bool HasCodeNearby(IReadOnlyList<string> lines, int index) =>
        Enumerable.Range(index - 2, 5).Any(near => near != index && near >= 0 && near < lines.Count && LooksLikeCode(lines[near]));

    private static bool IsBlankInsideCode(IReadOnlyList<string> lines, int index) =>
        lines[index].Trim().Length == 0 && index + 1 < lines.Count
        && (LooksLikeCode(lines[index + 1]) || lines[index + 1].TrimStart().StartsWith("# ", StringComparison.Ordinal));

    private static bool LooksLikeCode(string line) => CodeLinePattern().IsMatch(line);

    private static bool LooksLikeCapitalsHeading(string line)
    {
        string outsideBrackets = BracketsPattern().Replace(line, "");
        int letterCount = outsideBrackets.Count(char.IsLetter);
        return line.Length < 90
            && letterCount >= 4
            && !outsideBrackets.Any(char.IsLower)
            && outsideBrackets.IndexOfAny(['=', '≈', '⇔', '⇒']) < 0;
    }

    private static string SoftenCapitals(string heading) =>
        BracketsPattern().IsMatch(heading) || heading.Contains(' ', StringComparison.Ordinal) || heading.Length > 4
            ? CultureInfo.InvariantCulture.TextInfo.ToTitleCase(heading.ToLowerInvariant())
            : heading;

    private static bool LooksLikeFormula(string line)
    {
        if (line.Length > 110 || line.IndexOfAny(['=', '≈', '⇔', '≠', '≤', '≥', '∝', '∫', '∑']) < 0 || line.EndsWith('.'))
        {
            return false;
        }
        int wordCount = LongWordPattern().Matches(line).Count;
        return wordCount <= 2 || wordCount * 14 < line.Length;
    }

    // ── Plain text, for copying and previews ──────────────────────────

    private static void AppendPlainText(StringBuilder text, IReadOnlyList<NoteBlock> blocks)
    {
        foreach (NoteBlock block in blocks)
        {
            switch (block)
            {
                case NoteHeading heading:
                    text.AppendLine().AppendLine(StripInline(heading.Text));
                    break;
                case NoteParagraph paragraph:
                    text.AppendLine(StripInline(paragraph.Text)).AppendLine();
                    break;
                case NoteList list:
                    foreach (NoteListItem item in list.Items)
                    {
                        text.AppendLine($"{new string(' ', item.Level * 2)}{(item.Number is { } number ? $"{number}." : "•")} {StripInline(item.Text)}");
                    }
                    text.AppendLine();
                    break;
                case NoteCode code:
                    text.AppendLine(code.Text).AppendLine();
                    break;
                case NoteFormula formula:
                    text.AppendLine(string.Join('\n', formula.Lines.Select(FlattenMath))).AppendLine();
                    break;
                case NoteCallout callout:
                    text.AppendLine($"{(callout.Title.Length > 0 ? StripInline(callout.Title) : TitleOf(callout.Kind))}:");
                    AppendPlainText(text, callout.Blocks);
                    break;
                case NoteTable table:
                    text.AppendLine(string.Join('\t', table.Header.Select(StripInline)));
                    foreach (IReadOnlyList<string> row in table.Rows)
                    {
                        text.AppendLine(string.Join('\t', row.Select(StripInline)));
                    }
                    text.AppendLine();
                    break;
            }
        }
    }

    public static string TitleOf(NoteCalloutKind kind) => kind switch
    {
        NoteCalloutKind.Definition => "Definition",
        NoteCalloutKind.Example => "Example",
        NoteCalloutKind.Warning => "Watch out",
        NoteCalloutKind.Tip => "Tip",
        NoteCalloutKind.TryIt => "Try it yourself",
        _ => "Key idea"
    };

    private static string StripInline(string text) => InlinePattern().Replace(text, match =>
        match.Groups["math"].Success ? FlattenMath(match.Groups["math"].Value)
        : match.Groups.Cast<Group>().Skip(1).First(group => group.Success).Value);

    // A stacked fraction reads as "(a) / (b)" once it is on one line.
    private static string FlattenMath(string formula)
    {
        string text = NormalizeMath(formula);
        while (MathLayout.FindNext(text, 0) is { } part)
        {
            string flat = part.Kind == MathPartKind.Root
                ? $"√{Bracket(FlattenMath(part.Top))}"
                : $"{Bracket(FlattenMath(part.Top))} / {Bracket(FlattenMath(part.Bottom))}";
            text = text[..part.Index] + flat + text[(part.Index + part.Length)..];
        }
        return text.Replace("{", "").Replace("}", "");
    }

    private static string Bracket(string part) =>
        part.IndexOfAny([' ', '+', '−', '-']) < 0 || (part.EndsWith(')') && part.Count(character => character == '(') == 1) ? part : $"({part})";

    // Claude is asked for Unicode maths, but the odd LaTeX command still slips through.
    public static string NormalizeMath(string formula)
    {
        string result = LatexFractionPattern().Replace(formula, "{$1}/{$2}");
        result = LatexTextPattern().Replace(result, "$1");
        foreach ((string command, string symbol) in LatexSymbols)
        {
            result = Regex.Replace(result, $@"\\{command}(?![a-zA-Z])", symbol);
        }
        return result.Replace("\\,", " ").Replace("\\ ", " ");
    }

    private static readonly (string Command, string Symbol)[] LatexSymbols =
    [
        ("cdot", "·"), ("times", "×"), ("div", "÷"), ("pm", "±"), ("leq?", "≤"), ("geq?", "≥"), ("neq?", "≠"), ("approx", "≈"),
        ("cap", "∩"), ("cup", "∪"), ("mid", "|"), ("int", "∫"), ("sum", "∑"), ("prod", "∏"), ("sqrt", "√"), ("infty", "∞"), ("partial", "∂"),
        ("alpha", "α"), ("beta", "β"), ("gamma", "γ"), ("delta", "δ"), ("epsilon", "ε"), ("theta", "θ"), ("lambda", "λ"), ("mu", "μ"),
        ("pi", "π"), ("rho", "ρ"), ("sigma", "σ"), ("phi", "φ"), ("omega", "ω"), ("Delta", "Δ"), ("Sigma", "Σ"), ("Omega", "Ω"),
        ("Rightarrow", "⇒"), ("Leftrightarrow", "⇔"), ("iff", "⇔"), ("rightarrow", "→"), ("to", "→"), ("in", "∈"), ("left", ""), ("right", ""), ("quad", "   ")
    ];

    // ── Patterns ──────────────────────────────────────────────────────

    [GeneratedRegex(@"`(?<code>[^`\n]+)`|\*\*(?<bold>.+?)\*\*|==(?<mark>[^=\n].*?)==|\$(?=[^\s$])(?<math>[^$\n]{1,160}?)(?<=\S)\$(?!\d)|(?<![\w*])\*(?=\S)(?<italic>[^*\n]+?)(?<=\S)\*(?![\w*])|\[(?<link>[^\]\n]+)\]\(https?://[^)\s]+\)")]
    public static partial Regex InlinePattern();

    [GeneratedRegex(@"\\d?frac\{((?:[^{}]|\{[^{}]*\})+)\}\{((?:[^{}]|\{[^{}]*\})+)\}")]
    private static partial Regex LatexFractionPattern();

    [GeneratedRegex(@"\\(?:text|mathrm|mathbf|operatorname)\{([^{}]*)\}")]
    private static partial Regex LatexTextPattern();

    [GeneratedRegex(@"^\s*>\s?")]
    private static partial Regex QuotePrefixPattern();

    [GeneratedRegex(@"^\s*\[!(\w+)\]\s*(.*)$")]
    private static partial Regex CalloutPattern();

    [GeneratedRegex(@"^\s*\|?\s*:?-{2,}:?\s*(\|\s*:?-{2,}:?\s*)*\|?\s*$")]
    private static partial Regex TableRulePattern();

    [GeneratedRegex(@"(?<!\\)\|")]
    private static partial Regex TableCellPattern();

    [GeneratedRegex(@"^([-*_])\1{2,}$")]
    private static partial Regex DividerPattern();

    [GeneratedRegex(@"^(#{1,6})\s+(.+)$")]
    private static partial Regex HeadingPattern();

    [GeneratedRegex(@"^(\s*)([-*•–‣]|\d{1,2}[.)])\s+(.+)$")]
    private static partial Regex ListItemPattern();

    [GeneratedRegex(@"^\[[ xX]\]\s*")]
    private static partial Regex CheckBoxPattern();

    [GeneratedRegex(@"\*\*\S.*?\*\*")]
    private static partial Regex BoldPattern();

    [GeneratedRegex(@"\([^)]*\)")]
    private static partial Regex BracketsPattern();

    [GeneratedRegex(@"\b\p{L}{4,}\b")]
    private static partial Regex LongWordPattern();

    [GeneratedRegex(@"^(\s*)(def \w+\(.*|class \w+.*:|return\b.*|import \w+.*|from \w+ import .*|print\(.*|(for|while|if|elif|else|try|except|with)\b.*:|[a-z_][\w.]+\(.*\)\s*(->.*|#.*)?|[A-Za-z_]\w*(\[[^\]]*\])? [-+*/]?= (lambda\b.*|list\(.*|\[.*|\{.*|['""].*|[a-z_][\w.]*\(.*)|(const|let|var|function|public|private|SELECT)\b.*)$")]
    private static partial Regex CodeLinePattern();
}
