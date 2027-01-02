namespace Tansy.Windows.Services.Notes;

public enum MathPartKind { Fraction, Root }

// A part of a formula that is built up instead of written on one line. Bottom is empty for a root.
public sealed record MathPart(MathPartKind Kind, int Index, int Length, string Top, string Bottom);

// Finds {a}/{b} and √{a}. Counts braces, so that one may stand inside the other.
public static class MathLayout
{
    public static MathPart? FindNext(string formula, int start)
    {
        for (int index = start; index < formula.Length; index += 1)
        {
            if (formula[index] == '√' && ReadGroup(formula, index + 1) is { } root)
            {
                return new MathPart(MathPartKind.Root, index, root.End - index, root.Text, "");
            }
            // The braces of x^{2} only say what is raised.
            if (formula[index] != '{' || (index > 0 && formula[index - 1] is '^' or '_'))
            {
                continue;
            }
            if (ReadGroup(formula, index) is not { } top)
            {
                continue;
            }
            int slash = SkipSpaces(formula, top.End);
            if (slash < formula.Length && formula[slash] == '/' && ReadGroup(formula, SkipSpaces(formula, slash + 1)) is { } bottom)
            {
                return new MathPart(MathPartKind.Fraction, index, bottom.End - index, top.Text, bottom.Text);
            }
        }
        return null;
    }

    private static (string Text, int End)? ReadGroup(string formula, int start)
    {
        if (start >= formula.Length || formula[start] != '{')
        {
            return null;
        }
        int depth = 0;
        for (int index = start; index < formula.Length; index += 1)
        {
            depth += formula[index] switch { '{' => 1, '}' => -1, _ => 0 };
            if (depth == 0)
            {
                string text = formula[(start + 1)..index].Trim();
                return text.Length == 0 ? null : (text, index + 1);
            }
        }
        return null;
    }

    private static int SkipSpaces(string formula, int index)
    {
        while (index < formula.Length && formula[index] == ' ')
        {
            index += 1;
        }
        return index;
    }
}
