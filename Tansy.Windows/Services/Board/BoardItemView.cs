using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Tansy.Windows.Models.Board;
using Tansy.Windows.Views;
using Path = System.Windows.Shapes.Path;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace Tansy.Windows.Services.Board;

// Shows one item. It can draw itself stroke by stroke, the way someone would at a whiteboard.
internal sealed partial class BoardItemView : Canvas
{
    private const double SmallestTextSize = 12;
    private const double TextPadding = 12;
    private static readonly TimeSpan FadeTime = TimeSpan.FromMilliseconds(260);

    private Rect plotArea;
    private BoardPlotScale? plotScale;
    private readonly List<(string Name, IReadOnlyList<Point> Points, bool IsLine)> plotLines = [];
    private readonly List<Path> strokes = [];
    private readonly List<UIElement> fadingParts = [];
    private readonly IReadOnlyList<Point> route;

    public BoardItem Item { get; private set; }

    public BoardItemView(BoardItem item, IReadOnlyList<Point> initializedRoute)
    {
        Item = item;
        route = initializedRoute;
        IsHitTestVisible = false;
        SetZIndex(this, item.Kind == BoardItemKind.Frame ? 0 : 1);

        switch (item.Kind)
        {
            case BoardItemKind.Text:
                AddFading(BuildText(item, TextSizeOf(item), item.HasChosenWidth ? item.Width : double.PositiveInfinity, TextAlignment.Left));
                break;
            case BoardItemKind.Table:
                AddFading(BuildTable(item));
                break;
            case BoardItemKind.Plot:
                BuildPlot(item);
                break;
            case BoardItemKind.Line or BoardItemKind.Arrow or BoardItemKind.Curve or BoardItemKind.Pencil:
                BuildPath(item);
                break;
            default:
                BuildShape(item);
                break;
        }
        PlaceAtItem();
    }

    // Moving an item is common, and does not need its text to be laid out again.
    public bool TryShow(BoardItem item, IReadOnlyList<Point> newRoute)
    {
        bool isSameShape = item.IsPath
            ? ReferenceEquals(item, Item) && newRoute.SequenceEqual(route)
            : ReferenceEquals(item, Item) || (Item with { X = item.X, Y = item.Y }) == item;
        if (isSameShape)
        {
            Item = item;
            PlaceAtItem();
        }
        return isSameShape;
    }

    // Where a point on the board is in the units of this graph. Empty for anything but a graph.
    public string DescribePlotPoint(Point boardPoint)
    {
        Point point = boardPoint - new Vector(Item.X, Item.Y);
        if (plotScale is null || !plotArea.Contains(point))
        {
            return "";
        }
        double x = plotScale.XMin + ((point.X - plotArea.Left) / plotArea.Width * (plotScale.XMax - plotScale.XMin));
        double y = plotScale.YMin + ((plotArea.Bottom - point.Y) / plotArea.Height * (plotScale.YMax - plotScale.YMin));
        string line = FindPlotLine(point) is { } name ? $", on {name}" : "";
        return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{line}, near {x:G4}, {y:G4} on its axes");
    }

    private string? FindPlotLine(Point point)
    {
        const double reach = 12;
        return plotLines
            .Select(line => (line.Name, Distance: line.IsLine && line.Points.Count > 1
                ? Enumerable.Range(0, line.Points.Count - 1).Min(index => BoardGeometry.DistanceToSegment(point, line.Points[index], line.Points[index + 1]))
                : line.Points.Select(place => (place - point).Length).DefaultIfEmpty(double.PositiveInfinity).Min()))
            .Where(line => line.Distance <= reach)
            .OrderBy(line => line.Distance)
            .Select(line => line.Name)
            .FirstOrDefault();
    }

    // Where on the board to point for this item, with the area that has to be in view.
    public (Point Place, Rect Area) FindPointingPlace(string detail)
    {
        Rect bounds = Item.IsPath ? new Rect() : new Rect(Item.X, Item.Y, Item.Width, Item.Height);
        if (Item.IsPath && route.Count > 0)
        {
            Point middle = route[route.Count / 2];
            return (route.Count == 2 ? route[0] + ((route[1] - route[0]) / 2) : middle, new Rect(route[0], route[^1]));
        }

        Match axes = AxisPointPattern().Match(detail);
        if (axes.Success && plotScale is not null)
        {
            double x = double.Parse(axes.Groups["x"].Value, System.Globalization.CultureInfo.InvariantCulture);
            double y = double.Parse(axes.Groups["y"].Value, System.Globalization.CultureInfo.InvariantCulture);
            return (new Point(
                Item.X + plotArea.Left + (Math.Clamp((x - plotScale.XMin) / (plotScale.XMax - plotScale.XMin), 0, 1) * plotArea.Width),
                Item.Y + plotArea.Bottom - (Math.Clamp((y - plotScale.YMin) / (plotScale.YMax - plotScale.YMin), 0, 1) * plotArea.Height)), bounds);
        }
        if (detail.Length > 0 && BoardSymbolFinder.FindText(this, detail) is { } textBounds)
        {
            return (new Point(Item.X + textBounds.Left + (textBounds.Width / 2), Item.Y + textBounds.Bottom - (textBounds.Height * 0.2)), bounds);
        }

        // At the bottom, so that the arrow hangs below the words instead of covering them.
        return Item.Kind switch
        {
            BoardItemKind.Text => (new Point(Item.X + Math.Min(Item.Width / 2, 70), Item.Y + Item.Height - 3), bounds),
            BoardItemKind.Plot => (BoardGeometry.CenterOf(Rect.Offset(plotArea, Item.X, Item.Y)), bounds),
            BoardItemKind.Frame => (new Point(Item.X, Item.Y + 18), bounds),
            // Under the whole table, so that no single number seems to be meant.
            BoardItemKind.Table => (new Point(Item.X + (Item.Width / 2), Item.Y + Item.Height + 3), bounds),
            _ => (new Point(Item.X + (Item.Width * 0.8), Item.Y + Item.Height - 6), bounds)
        };
    }

    [GeneratedRegex(@"^\s*\(?(?<x>-?\d+(?:\.\d+)?)\s*,\s*(?<y>-?\d+(?:\.\d+)?)\)?\s*$")]
    private static partial Regex AxisPointPattern();

    // The letter, number or word at a point on the board.
    public BoardSymbol? FindSymbol(Point boardPoint)
    {
        Vector place = Item.IsPath ? new Vector() : new Vector(Item.X, Item.Y);
        BoardSymbol? symbol = BoardSymbolFinder.FindAt(this, boardPoint - place);
        return symbol is null ? null : symbol with { Bounds = Rect.Offset(symbol.Bounds, place) };
    }

    private void PlaceAtItem()
    {
        // The points of a line already say where it is.
        SetLeft(this, Item.IsPath ? 0 : Item.X);
        SetTop(this, Item.IsPath ? 0 : Item.Y);
    }

    // ── Drawing it stroke by stroke ───────────────────────────────────

    public TimeSpan Reveal(TimeSpan delay)
    {
        TimeSpan strokeTime = TimeSpan.Zero;
        foreach (Path stroke in strokes)
        {
            double length = Math.Max(MeasureLength(stroke.Data) / stroke.StrokeThickness, 1);
            TimeSpan duration = TimeSpan.FromMilliseconds(Math.Clamp(length * stroke.StrokeThickness * 0.9, 200, 700));
            strokeTime = duration > strokeTime ? duration : strokeTime;
            DoubleCollection finalDashes = stroke.StrokeDashArray;
            stroke.StrokeDashArray = [length, length * 2];

            DoubleAnimation draw = new(length, 0, duration) { BeginTime = delay, EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut } };
            draw.Completed += (_, _) =>
            {
                stroke.BeginAnimation(Shape.StrokeDashOffsetProperty, null);
                stroke.StrokeDashArray = finalDashes;
            };
            stroke.StrokeDashOffset = length;
            stroke.BeginAnimation(Shape.StrokeDashOffsetProperty, draw);
            stroke.StrokeDashOffset = 0;
            FadeIn(stroke, delay, TimeSpan.FromMilliseconds(40));
        }

        TimeSpan textDelay = delay + (strokeTime * 0.6);
        foreach (UIElement part in fadingParts)
        {
            FadeIn(part, textDelay, FadeTime);
        }
        return (strokeTime * 0.6) + (fadingParts.Count > 0 ? FadeTime : TimeSpan.Zero);
    }

    private static void FadeIn(UIElement element, TimeSpan delay, TimeSpan duration)
    {
        double finalOpacity = element.Opacity;
        DoubleAnimationUsingKeyFrames fade = new() { FillBehavior = FillBehavior.Stop };
        fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        fade.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(delay)));
        fade.KeyFrames.Add(new LinearDoubleKeyFrame(finalOpacity, KeyTime.FromTimeSpan(delay + duration)));
        element.BeginAnimation(OpacityProperty, fade);
    }

    private static double MeasureLength(Geometry geometry)
    {
        double length = 0;
        foreach (PathFigure figure in geometry.GetFlattenedPathGeometry().Figures)
        {
            Point previous = figure.StartPoint;
            IEnumerable<Point> points = figure.Segments.SelectMany(segment => segment switch
            {
                PolyLineSegment line => line.Points,
                LineSegment line => [line.Point],
                _ => Enumerable.Empty<Point>()
            });
            foreach (Point point in figure.IsClosed ? points.Append(figure.StartPoint) : points)
            {
                length += (point - previous).Length;
                previous = point;
            }
        }
        return length;
    }

    // ── Shapes ────────────────────────────────────────────────────────

    private void BuildShape(BoardItem item)
    {
        bool isNote = item.Kind == BoardItemKind.Note;
        bool isFrame = item.Kind == BoardItemKind.Frame;
        double inset = item.Thickness / 2;
        Rect outlineBounds = new(inset, inset, Math.Max(item.Width - item.Thickness, 1), Math.Max(item.Height - item.Thickness, 1));
        Geometry outline = BoardGeometry.BuildOutline(item.Kind, outlineBounds);

        if (isNote || item.IsFilled)
        {
            Path fill = new() { Data = outline };
            fill.SetResourceReference(Shape.FillProperty, isNote ? "HighlightBackground" : FillKey(item.Color));
            AddFading(fill);
        }
        if (!isNote)
        {
            AddStroke(outline, StrokeKey(item.Color), isFrame ? Math.Min(item.Thickness, 1.5) : item.Thickness, item.IsDashed || isFrame);
        }
        if (item.Text.Length == 0)
        {
            return;
        }

        if (isFrame)
        {
            TextBlock title = BuildText(item with { Text = $"**{item.Text}**" }, TextSizeOf(item), item.Width - (2 * TextPadding), TextAlignment.Left);
            title.SetResourceReference(TextBlock.ForegroundProperty, StrokeKey(item.Color));
            SetLeft(title, TextPadding);
            SetTop(title, 7);
            AddFading(title);
            return;
        }

        Rect textArea = GetTextArea(item);
        TextBlock text = BuildFittedText(item, textArea.Size, isNote || IsList(item) ? TextAlignment.Left : TextAlignment.Center);
        if (isNote)
        {
            text.SetResourceReference(TextBlock.ForegroundProperty, "HighlightLabel");
        }
        text.Width = textArea.Width;
        SetLeft(text, textArea.Left);
        SetTop(text, isNote ? textArea.Top : textArea.Top + Math.Max((textArea.Height - text.DesiredSize.Height) / 2, 0));
        AddFading(text);
    }

    // Steps and bullets are hard to follow when every line starts somewhere else.
    private static bool IsList(BoardItem item) => item.Kind == BoardItemKind.Rectangle && ListLinePattern().Count(item.Text) >= 2;

    [GeneratedRegex(@"^\s*(\*\*)?([-•]|\d{1,2}[.)])(\*\*)?\s", RegexOptions.Multiline)]
    private static partial Regex ListLinePattern();

    // The part of a shape that has room for words.
    private static Rect GetTextArea(BoardItem item)
    {
        (double left, double top, double width, double height) = item.Kind switch
        {
            BoardItemKind.Ellipse => (0.13, 0.13, 0.74, 0.74),
            BoardItemKind.Diamond => (0.2, 0.22, 0.6, 0.56),
            BoardItemKind.Triangle => (0.24, 0.45, 0.52, 0.5),
            BoardItemKind.Star => (0.28, 0.35, 0.44, 0.35),
            _ => (0.0, 0.0, 1.0, 1.0)
        };
        double padding = item.Kind is BoardItemKind.Rectangle or BoardItemKind.Note ? TextPadding : 0;
        return new Rect(
            (item.Width * left) + padding,
            (item.Height * top) + (padding * 0.7),
            Math.Max((item.Width * width) - (2 * padding), 10),
            Math.Max((item.Height * height) - (1.4 * padding), 10));
    }

    private void BuildPath(BoardItem item)
    {
        if (route.Count < 2)
        {
            return;
        }

        List<Point> linePoints = route.ToList();
        bool isSmooth = item.Kind is BoardItemKind.Curve or BoardItemKind.Pencil;
        if (item.Kind == BoardItemKind.Arrow)
        {
            Vector direction = linePoints[^1] - linePoints[^2];
            if (direction.Length > 0.001)
            {
                direction.Normalize();
                Vector sideways = new(-direction.Y, direction.X);
                double headLength = 9 + (item.Thickness * 2);
                Point tip = linePoints[^1];
                Point headBase = tip - (direction * headLength);
                Path head = new() { Data = BoardGeometry.BuildPolygon([tip, headBase + (sideways * headLength * 0.45), headBase - (sideways * headLength * 0.45)]) };
                head.SetResourceReference(Shape.FillProperty, StrokeKey(item.Color));
                AddFading(head);
                // A thick line would otherwise stick out past the tip.
                linePoints[^1] = tip - (direction * headLength * 0.8);
            }
        }

        AddStroke(isSmooth ? BoardGeometry.BuildCurve(linePoints) : BoardGeometry.BuildPolygon(linePoints, isClosed: false), StrokeKey(item.Color), item.Thickness, item.IsDashed);
        if (item.Text.Length > 0)
        {
            AddPathLabel(item);
        }
    }

    // The label sits in a gap in the line, in the middle of its longest straight part so that it
    // never hides a corner.
    private void AddPathLabel(BoardItem item)
    {
        const double widestLabel = 190;
        int longest = Enumerable.Range(0, route.Count - 1).MaxBy(index => (route[index + 1] - route[index]).Length);
        Point middle = route[longest] + ((route[longest + 1] - route[longest]) / 2);

        TextBlock text = BuildText(item, TextSizeOf(item), widestLabel, TextAlignment.Center);
        Border label = new() { Child = text, Padding = new Thickness(5, 1, 5, 2), CornerRadius = new CornerRadius(4) };
        label.SetResourceReference(Border.BackgroundProperty, "ContentBackground");
        label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        SetLeft(label, middle.X - (label.DesiredSize.Width / 2));
        SetTop(label, middle.Y - (label.DesiredSize.Height / 2));
        AddFading(label);
    }

    private void AddStroke(Geometry geometry, string colorKey, double thickness, bool isDashed)
    {
        Path stroke = new()
        {
            Data = geometry,
            StrokeThickness = thickness,
            StrokeLineJoin = PenLineJoin.Round,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round
        };
        if (isDashed)
        {
            stroke.StrokeDashArray = [4, 3.5];
        }
        stroke.SetResourceReference(Shape.StrokeProperty, colorKey);
        strokes.Add(stroke);
        Children.Add(stroke);
    }

    private void AddFading(UIElement part)
    {
        fadingParts.Add(part);
        Children.Add(part);
    }

    // ── Text ──────────────────────────────────────────────────────────

    public static double TextSizeOf(BoardItem item) => item.TextSize > 0
        ? Math.Clamp(item.TextSize, 10, 120)
        : item.Kind switch
        {
            BoardItemKind.Text => 20,
            BoardItemKind.Table => 16,
            BoardItemKind.Plot => 17,
            _ when item.IsPath => 15,
            _ => 18
        };

    private static TextBlock BuildText(BoardItem item, double size, double widestWidth, TextAlignment alignment)
    {
        TextBlock text = new()
        {
            FontSize = size,
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = alignment,
            MaxWidth = Math.Max(widestWidth, 10)
        };
        text.SetResourceReference(TextBlock.FontFamilyProperty, "TextFont");
        text.SetResourceReference(TextBlock.ForegroundProperty, item.Kind == BoardItemKind.Text ? StrokeKey(item.Color) : "LabelPrimary");
        new NoteDocumentBuilder(size / 15).AddText(text.Inlines, item.Text);
        text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return text;
    }

    private static TextBlock BuildFittedText(BoardItem item, Size area, TextAlignment alignment)
    {
        double size = TextSizeOf(item);
        while (true)
        {
            TextBlock text = BuildText(item, size, area.Width, alignment);
            if (size <= SmallestTextSize || (text.DesiredSize.Height <= area.Height + 1 && LongestWordFits(item.Text, size, area.Width)))
            {
                return text;
            }
            size = Math.Max(size - 1, SmallestTextSize);
        }
    }

    // Breaking a word in two is worse than making it a little smaller.
    private static bool LongestWordFits(string text, double size, double width) =>
        text.Split([' ', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(word => word.Length).DefaultIfEmpty().Max() * size * 0.5 <= width || text.Contains('$');

    // Words need the space they need, so text, tables and full shapes grow to hold them.
    public static BoardItem FitToContent(BoardItem item)
    {
        switch (item.Kind)
        {
            case BoardItemKind.Text:
                Size textSize = BuildText(item, TextSizeOf(item), item.HasChosenWidth ? item.Width : double.PositiveInfinity, TextAlignment.Left).DesiredSize;
                return item with { Width = item.HasChosenWidth ? item.Width : textSize.Width, Height = textSize.Height };
            case BoardItemKind.Table:
                FrameworkElement table = BuildTable(item);
                table.Measure(new Size(item.Width, double.PositiveInfinity));
                return item with { Height = table.DesiredSize.Height };
            case BoardItemKind.Rectangle or BoardItemKind.Note or BoardItemKind.Ellipse or BoardItemKind.Diamond or BoardItemKind.Triangle when item.Text.Length > 0:
                Rect area = GetTextArea(item);
                double missingHeight = BuildFittedText(item, area.Size, TextAlignment.Center).DesiredSize.Height - area.Height;
                return missingHeight > 1 ? item with { Height = item.Height + (missingHeight * item.Height / area.Height) } : item;
            default:
                return item;
        }
    }

    // ── Table ─────────────────────────────────────────────────────────

    private static Border BuildTable(BoardItem item)
    {
        int columnCount = item.Rows.Count == 0 ? 0 : item.Rows.Max(row => row.Count);
        Grid grid = new();
        for (int column = 0; column < columnCount; column += 1)
        {
            int longest = item.Rows.Max(row => column < row.Count ? row[column].Length : 0);
            grid.ColumnDefinitions.Add(new ColumnDefinition
            {
                Width = new GridLength(Math.Clamp(longest, 6, 34), GridUnitType.Star),
                MinWidth = Math.Min(MeasureLongestWord(item, column) + (2 * TextPadding) + 1, item.Width / columnCount)
            });
        }

        for (int rowIndex = 0; rowIndex < item.Rows.Count; rowIndex += 1)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (int column = 0; column < columnCount; column += 1)
            {
                string cellText = column < item.Rows[rowIndex].Count ? item.Rows[rowIndex][column] : "";
                bool isHeader = rowIndex == 0;
                TextBlock text = BuildText(item with { Text = cellText }, TextSizeOf(item), double.PositiveInfinity, TextAlignment.Left);
                text.FontWeight = isHeader ? FontWeights.SemiBold : FontWeights.Normal;
                text.VerticalAlignment = VerticalAlignment.Center;
                Border cell = new()
                {
                    Child = text,
                    Padding = new Thickness(TextPadding, 8, TextPadding, 9),
                    BorderThickness = new Thickness(0, isHeader ? 0 : 1, 0, 0)
                };
                cell.SetResourceReference(Border.BorderBrushProperty, "Stroke");
                if (isHeader)
                {
                    cell.SetResourceReference(Border.BackgroundProperty, item.Color == BoardColors.Default ? "TableHeader" : FillKey(item.Color));
                }
                Grid.SetRow(cell, rowIndex);
                Grid.SetColumn(cell, column);
                grid.Children.Add(cell);
            }
        }

        Border frame = new() { Child = grid, Width = Math.Max(item.Width, 60), BorderThickness = new Thickness(1.5), CornerRadius = new CornerRadius(4) };
        frame.SetResourceReference(Border.BorderBrushProperty, item.Color == BoardColors.Default ? "Stroke" : StrokeKey(item.Color));
        frame.SetResourceReference(Border.BackgroundProperty, "ContentBackground");
        return frame;
    }

    private static double MeasureLongestWord(BoardItem item, int column) => item.Rows
        .Where(row => column < row.Count && !row[column].Contains('$'))
        .SelectMany(row => row[column].Split([' ', '\n'], StringSplitOptions.RemoveEmptyEntries))
        .Select(word => BuildText(item with { Text = $"**{word.Replace("*", "")}**" }, TextSizeOf(item), double.PositiveInfinity, TextAlignment.Left).DesiredSize.Width)
        .DefaultIfEmpty()
        .Max();

    // ── Plot ──────────────────────────────────────────────────────────

    private void BuildPlot(BoardItem item)
    {
        BoardPlot plot = item.Plot ?? new BoardPlot();
        double textSize = TextSizeOf(item);
        double smallSize = Math.Max(textSize - 2, 11);
        BoardPlotScale scale = new(plot);

        // "Day 1.5" means nothing.
        List<BoardSeries> dataSeries = plot.Series.Where(series => series.Formula.Length == 0).ToList();
        bool countsInWholes = dataSeries.Count > 0 && dataSeries.All(series => series.Points.All(point => double.IsInteger(point[0])));

        List<(double Value, string Name)> yTicks = BoardPlotScale.ChooseTicks(scale.YMin, scale.YMax, Math.Clamp((int)(item.Height / 55), 2, 7));
        List<(double Value, string Name)> xTicks = plot.XNames.Count > 0
            ? plot.XNames.Select((name, index) => (index + 1.0, name)).Where(tick => tick.Item1 >= scale.XMin && tick.Item1 <= scale.XMax).ToList()
            : BoardPlotScale.ChooseTicks(scale.XMin, scale.XMax, Math.Clamp((int)(item.Width / 80), 2, 10), countsInWholes);

        TextBlock Label(string text, double size, string colorKey, double widest = double.PositiveInfinity)
        {
            TextBlock label = BuildText(item with { Text = text }, size, widest, TextAlignment.Left);
            label.SetResourceReference(TextBlock.ForegroundProperty, colorKey);
            return label;
        }

        // The title and the names of the lines go above the graph.
        double top = 0;
        if (item.Text.Length > 0)
        {
            TextBlock title = Label($"**{item.Text}**", textSize + 1, "LabelPrimary", item.Width);
            AddFading(title);
            top = title.DesiredSize.Height + 4;
        }
        top += AddLegend(plot, item.Width, top, smallSize, Label);
        if (plot.YLabel.Length > 0)
        {
            TextBlock yLabel = Label(plot.YLabel, smallSize, "LabelSecondary", item.Width);
            SetTop(yLabel, top);
            AddFading(yLabel);
            top += yLabel.DesiredSize.Height + 2;
        }

        List<TextBlock> yTickLabels = yTicks.Select(tick => Label(tick.Name, smallSize, "LabelSecondary")).ToList();
        double left = yTickLabels.Select(label => label.DesiredSize.Width).DefaultIfEmpty().Max() + 10;
        double tickHeight = smallSize * 1.5;
        double bottom = tickHeight + (plot.XLabel.Length > 0 ? tickHeight + 2 : 0) + 4;
        Rect area = new(left, top + 6, Math.Max(item.Width - left - 10, 20), Math.Max(item.Height - top - bottom - 6, 20));

        plotArea = area;
        plotScale = scale;

        Point Place(double x, double y) => new(
            area.Left + ((x - scale.XMin) / (scale.XMax - scale.XMin) * area.Width),
            area.Bottom - ((y - scale.YMin) / (scale.YMax - scale.YMin) * area.Height));

        for (int index = 0; index < yTicks.Count; index += 1)
        {
            double y = Place(scale.XMin, yTicks[index].Value).Y;
            Line gridLine = new() { X1 = area.Left, X2 = area.Right, Y1 = y, Y2 = y, StrokeThickness = 1 };
            gridLine.SetResourceReference(Shape.StrokeProperty, "Separator");
            AddFading(gridLine);
            SetLeft(yTickLabels[index], left - 8 - yTickLabels[index].DesiredSize.Width);
            SetTop(yTickLabels[index], y - (yTickLabels[index].DesiredSize.Height / 2));
            AddFading(yTickLabels[index]);
        }

        // Names that would run into each other are left out.
        double freeFrom = double.NegativeInfinity;
        foreach ((double value, string name) in xTicks)
        {
            TextBlock label = Label(name, smallSize, "LabelSecondary");
            double x = Place(value, scale.YMin).X - (label.DesiredSize.Width / 2);
            if (x < freeFrom)
            {
                continue;
            }
            freeFrom = x + label.DesiredSize.Width + 6;
            SetLeft(label, x);
            SetTop(label, area.Bottom + 5);
            AddFading(label);
        }
        if (plot.XLabel.Length > 0)
        {
            TextBlock xLabel = Label(plot.XLabel, smallSize, "LabelSecondary", item.Width);
            SetLeft(xLabel, area.Left + Math.Max((area.Width - xLabel.DesiredSize.Width) / 2, 0));
            SetTop(xLabel, area.Bottom + 5 + tickHeight);
            AddFading(xLabel);
        }

        AddStroke(BoardGeometry.BuildPolygon([area.TopLeft, area.BottomLeft, area.BottomRight], isClosed: false), "LabelSecondary", 1.5, isDashed: false);

        int firstSeriesPart = Children.Count;
        // Bands and bars go behind the lines.
        foreach (BoardSeries series in plot.Series.OrderBy(series => series.Style is BoardSeriesStyle.Band or BoardSeriesStyle.Area ? 0 : series.Style is BoardSeriesStyle.Bars ? 1 : 2))
        {
            AddSeries(series, scale, area, Place);
        }
        for (int index = firstSeriesPart; index < Children.Count; index += 1)
        {
            // Values outside the axes must not run over the labels.
            Children[index].Clip = new RectangleGeometry(new Rect(area.Left - 6, area.Top - 6, area.Width + 12, area.Height + 12));
        }
        AddMarks(plot, area, smallSize, Place, Label);
    }

    // ── What is pointed out on a plot ─────────────────────────────────

    private void AddMarks(BoardPlot plot, Rect area, double textSize, Func<double, double, Point> place, Func<string, double, string, double, TextBlock> buildLabel)
    {
        List<Rect> takenAreas = [];
        foreach (BoardPlotMark mark in plot.Marks)
        {
            string colorKey = StrokeKey(mark.Color);
            Point start = place(mark.X ?? 0, mark.Y ?? 0);
            Point end = place(mark.X2 ?? mark.X ?? 0, mark.Y2 ?? mark.Y ?? 0);
            bool isPointOrMeasure = mark.X is not null && mark.Y is not null;
            List<Point> labelPlaces;
            if (isPointOrMeasure)
            {
                bool isMeasure = (end - start).Length > 1;
                if (isMeasure)
                {
                    AddStroke(BuildMeasure(start, end), colorKey, 2, isDashed: false);
                }
                else
                {
                    AddStroke(new EllipseGeometry(start, 7, 7), colorKey, 2.5, isDashed: false);
                }
                labelPlaces = ChoosePlacesAround(start + ((end - start) / 2), isMeasure ? 8 : 12);
            }
            else if (mark.X is not null && mark.X2 is not null)
            {
                Rect part = new(new Point(start.X, area.Top), new Point(end.X, area.Bottom));
                AddFilledPart(new RectangleGeometry(Rect.Intersect(part, area)), colorKey, 0.12);
                labelPlaces = new[] { 0.06, 0.18, 0.3, 0.45, 0.6, 0.75, 0.9 }.Select(share => new Point(part.Left + (part.Width / 2), area.Top + (area.Height * share))).ToList();
            }
            else if (mark.X is not null)
            {
                AddStroke(BoardGeometry.BuildPolygon([new(start.X, area.Top), new(start.X, area.Bottom)], isClosed: false), colorKey, 1.5, isDashed: true);
                labelPlaces = ChoosePlacesAround(new Point(start.X, area.Top + 12), 8);
            }
            else
            {
                AddStroke(BoardGeometry.BuildPolygon([new(area.Left, start.Y), new(area.Right, start.Y)], isClosed: false), colorKey, 1.5, isDashed: true);
                labelPlaces = [new(area.Right, start.Y - 14), new(area.Right, start.Y + 14), new(area.Left, start.Y - 14), new(area.Left, start.Y + 14)];
            }

            if (mark.Text.Length > 0)
            {
                plotLines.Add(($"the mark \"{mark.Text}\"", isPointOrMeasure ? [start, end] : [], true));
                takenAreas.Add(AddMarkLabel(buildLabel(mark.Text, textSize, colorKey, area.Width * 0.45), labelPlaces, takenAreas, area));
            }
        }
    }

    // Right, left, above and below come first, because a label there is the easiest to match up.
    private static List<Point> ChoosePlacesAround(Point point, double distance) =>
    [
        new(point.X + distance, point.Y), new(point.X - distance, point.Y), new(point.X, point.Y - distance), new(point.X, point.Y + distance),
        new(point.X + distance, point.Y - distance), new(point.X - distance, point.Y - distance), new(point.X + distance, point.Y + distance), new(point.X - distance, point.Y + distance),
        new(point.X + (distance * 3), point.Y - (distance * 3)), new(point.X - (distance * 3), point.Y - (distance * 3)), new(point.X + (distance * 3), point.Y + (distance * 3)), new(point.X - (distance * 3), point.Y + (distance * 3))
    ];

    // Puts the label where it covers the least of the graph.
    private Rect AddMarkLabel(TextBlock text, List<Point> places, List<Rect> takenAreas, Rect area)
    {
        Border label = new() { Child = text, Padding = new Thickness(4, 0, 4, 1), CornerRadius = new CornerRadius(4) };
        label.SetResourceReference(Border.BackgroundProperty, "ContentBackground");
        label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Size size = label.DesiredSize;

        Rect BoundsAt(Point place)
        {
            // The side of the label that faces what it is about touches the place.
            Point middle = places.Count == 12 ? places[0] + ((places[1] - places[0]) / 2) : place;
            double left = place.X > middle.X + 0.5 ? place.X : place.X < middle.X - 0.5 ? place.X - size.Width : place.X - (size.Width / 2);
            double top = place.Y > middle.Y + 0.5 ? place.Y : place.Y < middle.Y - 0.5 ? place.Y - size.Height : place.Y - (size.Height / 2);
            return new Rect(
                Math.Clamp(left, area.Left + 2, Math.Max(area.Right - size.Width, area.Left + 2)),
                Math.Clamp(top, area.Top, Math.Max(area.Bottom - size.Height - 2, area.Top)),
                size.Width,
                size.Height);
        }

        double CountCovered(Rect bounds) =>
            (takenAreas.Count(taken => taken.IntersectsWith(bounds)) * 1000)
            + plotLines.Sum(line => line.IsLine
                ? Enumerable.Range(0, Math.Max(line.Points.Count - 1, 0)).Count(index => Crosses(bounds, line.Points[index], line.Points[index + 1])) * 20.0 / Math.Max(line.Points.Count / 10.0, 1)
                : line.Points.Count(bounds.Contains) * 20);

        Rect best = places.Select(BoundsAt).MinBy(CountCovered);
        SetLeft(label, best.X);
        SetTop(label, best.Y);
        AddFading(label);
        return best;
    }

    private static bool Crosses(Rect bounds, Point start, Point end) =>
        Enumerable.Range(0, 9).Any(step => bounds.Contains(start + ((end - start) * step / 8)));

    // A line with an arrowhead at both ends, like a measurement on a plan.
    private static GeometryGroup BuildMeasure(Point start, Point end)
    {
        Vector direction = end - start;
        double headLength = Math.Min(7, direction.Length / 3);
        direction.Normalize();
        Vector sideways = new(-direction.Y * headLength * 0.6, direction.X * headLength * 0.6);
        Vector back = direction * headLength;
        return new GeometryGroup
        {
            Children =
            [
                BoardGeometry.BuildPolygon([start, end], isClosed: false),
                BoardGeometry.BuildPolygon([start + back + sideways, start, start + back - sideways], isClosed: false),
                BoardGeometry.BuildPolygon([end - back + sideways, end, end - back - sideways], isClosed: false)
            ]
        };
    }

    // ── Inside a plot ─────────────────────────────────────────────────

    private double AddLegend(BoardPlot plot, double width, double top, double size, Func<string, double, string, double, TextBlock> buildLabel)
    {
        WrapPanel legend = new() { Width = width };
        foreach (BoardSeries series in plot.Series.Where(series => series.Label.Length > 0 && series.Points.Count > 0))
        {
            Border swatch = new()
            {
                Width = series.Style == BoardSeriesStyle.Dots ? 10 : 14,
                Height = series.Style is BoardSeriesStyle.Line or BoardSeriesStyle.Dashed ? 3 : 10,
                CornerRadius = new CornerRadius(series.Style == BoardSeriesStyle.Dots ? 5 : 1.5),
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 2, 6, 0),
                Opacity = series.Style is BoardSeriesStyle.Band or BoardSeriesStyle.Area ? 0.35 : 1
            };
            swatch.SetResourceReference(Border.BackgroundProperty, StrokeKey(series.Color));
            StackPanel entry = new() { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new Thickness(0, 0, 16, 2) };
            entry.Children.Add(swatch);
            entry.Children.Add(buildLabel(series.Label, size, "LabelPrimary", width - 24));
            legend.Children.Add(entry);
        }
        if (legend.Children.Count == 0)
        {
            return 0;
        }

        legend.Measure(new Size(width, double.PositiveInfinity));
        SetTop(legend, top);
        AddFading(legend);
        return legend.DesiredSize.Height + 3;
    }

    private void AddSeries(BoardSeries series, BoardPlotScale scale, Rect area, Func<double, double, Point> place)
    {
        string colorKey = StrokeKey(series.Color);
        List<IReadOnlyList<double>> points = series.Points.Where(point => point.Count >= 2).ToList();
        if (series.Style != BoardSeriesStyle.Band && points.Count > 0)
        {
            bool isLine = series.Style is BoardSeriesStyle.Line or BoardSeriesStyle.Dashed;
            string shape = isLine ? "line" : series.Style.ToString().ToLowerInvariant();
            plotLines.Add(($"the {series.Color} {shape}{(series.Label.Length > 0 ? $" \"{series.Label}\"" : "")}", points.Select(point => place(point[0], point[1])).ToList(), isLine));
        }

        switch (series.Style)
        {
            case BoardSeriesStyle.Area when points.Count > 1:
                double baseline = Math.Clamp(0, scale.YMin, scale.YMax);
                AddFilledPart(
                    BoardGeometry.BuildPolygon([place(points[0][0], baseline), .. points.Select(point => place(point[0], point[1])), place(points[^1][0], baseline)]),
                    colorKey,
                    0.3);
                break;
            case BoardSeriesStyle.Band:
                List<IReadOnlyList<double>> ranges = points.Where(point => point.Count >= 3).ToList();
                AddFilledPart(
                    BoardGeometry.BuildPolygon(ranges.Select(range => place(range[0], range[2])).Concat(Enumerable.Reverse(ranges).Select(range => place(range[0], range[1])))),
                    colorKey,
                    0.2);
                break;
            case BoardSeriesStyle.Bars:
                double smallestStep = points.Zip(points.Skip(1), (first, second) => Math.Abs(second[0] - first[0])).Where(step => step > 0).DefaultIfEmpty(1).Min();
                double barWidth = Math.Min(smallestStep / (scale.XMax - scale.XMin) * area.Width * 0.62, 60);
                GeometryGroup bars = new();
                foreach (IReadOnlyList<double> point in points)
                {
                    Point end = place(point[0], point[1]);
                    Point start = place(point[0], Math.Clamp(0, scale.YMin, scale.YMax));
                    bars.Children.Add(new RectangleGeometry(new Rect(new Point(end.X - (barWidth / 2), end.Y), new Point(start.X + (barWidth / 2), start.Y))));
                }
                AddFilledPart(bars, colorKey, 0.75);
                break;
            case BoardSeriesStyle.Dots:
                GeometryGroup dots = new() { FillRule = FillRule.Nonzero };
                foreach (IReadOnlyList<double> point in points)
                {
                    dots.Children.Add(new EllipseGeometry(place(point[0], point[1]), 5, 5));
                }
                AddFilledPart(dots, colorKey, 1);
                break;
            default:
                AddStroke(
                    BoardGeometry.BuildPolygon(points.Select(point => place(point[0], point[1])), isClosed: false),
                    colorKey,
                    3,
                    series.Style == BoardSeriesStyle.Dashed);
                break;
        }
    }

    private void AddFilledPart(Geometry geometry, string colorKey, double opacity)
    {
        Path part = new() { Data = geometry, Opacity = opacity };
        part.SetResourceReference(Shape.FillProperty, colorKey);
        AddFading(part);
    }

    // ── Colours ───────────────────────────────────────────────────────

    public static string StrokeKey(string color) => color switch
    {
        "blue" => "BlueLabel",
        "green" => "GreenLabel",
        "orange" => "OrangeLabel",
        "purple" => "PurpleLabel",
        "red" => "Danger",
        _ => "LabelPrimary"
    };

    private static string FillKey(string color) => color switch
    {
        "blue" => "BlueTint",
        "green" => "GreenTint",
        "orange" => "OrangeTint",
        "purple" => "PurpleTint",
        "red" => "DangerFill",
        _ => "TableHeader"
    };
}
