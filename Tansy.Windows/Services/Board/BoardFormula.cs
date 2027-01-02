using System.Globalization;

namespace Tansy.Windows.Services.Board;

// Works out a formula in x, such as "100 + 5*x" or "exp(-x^2/2)", so that a curve on a graph is
// exact instead of a handful of points the model worked out in its head.
internal sealed class BoardFormula
{
    private const int MaximumDepth = 60;

    private static readonly Dictionary<string, Func<double, double>> Functions = new()
    {
        ["sin"] = Math.Sin,
        ["cos"] = Math.Cos,
        ["tan"] = Math.Tan,
        ["tanh"] = Math.Tanh,
        ["exp"] = Math.Exp,
        ["ln"] = Math.Log,
        ["log"] = Math.Log,
        ["log10"] = Math.Log10,
        ["log2"] = Math.Log2,
        ["sqrt"] = Math.Sqrt,
        ["abs"] = Math.Abs,
        ["floor"] = Math.Floor
    };

    private readonly string text;
    private readonly double x;
    private int position;
    private int depth;

    private BoardFormula(string initializedText, double initializedX)
    {
        text = initializedText;
        x = initializedX;
    }

    // Throws FormatException when it cannot be read.
    public static double Calculate(string formula, double x)
    {
        string text = formula.Replace(" ", "").Replace("**", "^").Replace('−', '-').Replace('·', '*').Replace('×', '*').Replace("π", "pi").ToLowerInvariant();
        text = text.StartsWith("y=", StringComparison.Ordinal) ? text[2..] : text;
        BoardFormula reader = new(text, x);
        double value = reader.ReadSum();
        return reader.position == text.Length ? value : throw new FormatException($"Cannot read the formula \"{formula}\".");
    }

    private bool Take(char character)
    {
        bool isNext = position < text.Length && text[position] == character;
        position += isNext ? 1 : 0;
        return isNext;
    }

    private double ReadSum()
    {
        depth += 1;
        if (depth > MaximumDepth)
        {
            throw new FormatException("The formula is too deep.");
        }
        double value = ReadProduct();
        while (true)
        {
            if (Take('+'))
            {
                value += ReadProduct();
            }
            else if (Take('-'))
            {
                value -= ReadProduct();
            }
            else
            {
                depth -= 1;
                return value;
            }
        }
    }

    private double ReadProduct()
    {
        double value = ReadSigned();
        while (true)
        {
            if (Take('*'))
            {
                value *= ReadSigned();
            }
            else if (Take('/'))
            {
                value /= ReadSigned();
            }
            else if (position < text.Length && (char.IsAsciiLetterOrDigit(text[position]) || text[position] == '('))
            {
                // 2x and 3(x+1)
                value *= ReadPower();
            }
            else
            {
                return value;
            }
        }
    }

    // -x^2 is -(x^2).
    private double ReadSigned()
    {
        bool isNegative = false;
        while (position < text.Length && text[position] is ('-' or '+'))
        {
            isNegative ^= text[position] == '-';
            position += 1;
        }
        double value = ReadPower();
        return isNegative ? -value : value;
    }

    private double ReadPower()
    {
        double value = ReadValue();
        return Take('^') ? Math.Pow(value, ReadSigned()) : value;
    }

    private double ReadValue()
    {
        if (Take('('))
        {
            double value = ReadSum();
            return Take(')') ? value : throw new FormatException("A bracket is missing.");
        }

        int start = position;
        while (position < text.Length && (char.IsAsciiDigit(text[position]) || text[position] == '.'))
        {
            position += 1;
        }
        if (position > start)
        {
            return double.Parse(text[start..position], CultureInfo.InvariantCulture);
        }

        while (position < text.Length && char.IsAsciiLetterOrDigit(text[position]))
        {
            position += 1;
            string name = text[start..position];
            if (position < text.Length && text[position] == '(' && Functions.TryGetValue(name, out Func<double, double>? function))
            {
                return function(ReadValue());
            }
        }
        return text[start..position] switch
        {
            "x" or "t" => x,
            "pi" => Math.PI,
            "e" => Math.E,
            _ => throw new FormatException($"The formula has an unknown part at {start}.")
        };
    }
}
