namespace Tansy.Windows.Models.Board;

public enum BoardItemKind { Rectangle, Ellipse, Triangle, Diamond, Star, Text, Note, Frame, Line, Arrow, Curve, Pencil, Plot, Table }

// One thing on the board. Positions are in board units, with y pointing down. Items never change:
// an edit replaces the item, which is what makes undo a matter of keeping the old list.
public sealed record BoardItem
{
    public required string Id { get; init; }
    public required BoardItemKind Kind { get; init; }
    public double X { get; init; }
    public double Y { get; init; }
    public double Width { get; init; }
    public double Height { get; init; }
    public string Text { get; init; } = "";
    public double TextSize { get; init; }
    // Text on its own is as wide as its words until someone chooses a width.
    public bool HasChosenWidth { get; init; } = true;
    public string Color { get; init; } = BoardColors.Default;
    public bool IsFilled { get; init; }
    public bool IsDashed { get; init; }
    public double Thickness { get; init; } = 2.5;
    // x0, y0, x1, y1 and so on, for lines, arrows, curves and pencil strokes.
    public IReadOnlyList<double> Points { get; init; } = [];
    // An arrow or line can be attached to items by id, and then follows them.
    public string? From { get; init; }
    public string? To { get; init; }
    public BoardPlot? Plot { get; init; }
    public IReadOnlyList<IReadOnlyList<string>> Rows { get; init; } = [];
    public bool IsByUser { get; init; }

    public bool IsPath => Kind is BoardItemKind.Line or BoardItemKind.Arrow or BoardItemKind.Curve or BoardItemKind.Pencil;
}

// A graph in its own units. The board works out the axes.
public sealed record BoardPlot
{
    public string XLabel { get; init; } = "";
    public string YLabel { get; init; } = "";
    public double? XMin { get; init; }
    public double? XMax { get; init; }
    public double? YMin { get; init; }
    public double? YMax { get; init; }
    // Names for x = 1, 2, 3 and so on, instead of numbers.
    public IReadOnlyList<string> XNames { get; init; } = [];
    public IReadOnlyList<BoardSeries> Series { get; init; } = [];
    public IReadOnlyList<BoardPlotMark> Marks { get; init; } = [];
}

// Something pointed out on a graph, in the graph's own units. X and Y mark a point, all four
// measure from one point to another, X or Y alone is a line across, and X with X2 is a shaded part.
public sealed record BoardPlotMark
{
    public double? X { get; init; }
    public double? Y { get; init; }
    public double? X2 { get; init; }
    public double? Y2 { get; init; }
    public string Text { get; init; } = "";
    public string Color { get; init; } = "orange";
}

// An area is filled between its line and zero.
public enum BoardSeriesStyle { Line, Dashed, Dots, Bars, Band, Area }

public sealed record BoardSeries
{
    public string Label { get; init; } = "";
    public string Color { get; init; } = "blue";
    public BoardSeriesStyle Style { get; init; }
    // Where the points came from, when they were worked out from a formula in x.
    public string Formula { get; init; } = "";
    // x and y for each point. A band has x, low and high.
    public IReadOnlyList<IReadOnlyList<double>> Points { get; init; } = [];
}

public static class BoardColors
{
    public const string Default = "default";

    // The names match colours in both themes, so a drawing stays readable when the theme changes.
    public static readonly IReadOnlyList<string> All = [Default, "blue", "green", "orange", "red", "purple"];
}
