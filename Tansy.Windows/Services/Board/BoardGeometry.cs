using System.Windows;
using System.Windows.Media;
using Tansy.Windows.Models.Board;
using Point = System.Windows.Point;

namespace Tansy.Windows.Services.Board;

// Where things are on the board: outlines, the routes of arrows, and what is under the mouse.
internal static class BoardGeometry
{
    private const double GapBeforeItem = 6;

    public static Rect GetBounds(BoardItem item, IReadOnlyList<BoardItem> items)
    {
        if (!item.IsPath)
        {
            return new Rect(item.X, item.Y, Math.Max(item.Width, 1), Math.Max(item.Height, 1));
        }

        Rect bounds = Rect.Empty;
        foreach (Point point in GetRoute(item, items))
        {
            bounds.Union(point);
        }
        return bounds;
    }

    public static Rect GetBounds(IEnumerable<BoardItem> selectedItems, IReadOnlyList<BoardItem> items)
    {
        Rect bounds = Rect.Empty;
        foreach (BoardItem item in selectedItems)
        {
            bounds.Union(GetBounds(item, items));
        }
        return bounds;
    }

    // ── Lines and arrows ──────────────────────────────────────────────

    public static List<Point> GetRoute(BoardItem item, IReadOnlyList<BoardItem> items)
    {
        List<Point> route = [];
        for (int index = 0; index + 1 < item.Points.Count; index += 2)
        {
            route.Add(new Point(item.Points[index], item.Points[index + 1]));
        }

        BoardItem? from = Find(item.From, items);
        BoardItem? to = Find(item.To, items);
        if (from is not null && to is not null && route.Count == 0)
        {
            return ConnectDirectly(from, to);
        }

        if (from is not null && route.Count > 0)
        {
            route.Insert(0, LeaveTowards(BoundsOf(from), from.Kind, route[0]));
        }
        if (to is not null && route.Count > 0)
        {
            route.Add(LeaveTowards(BoundsOf(to), to.Kind, route[^1]));
        }
        return route;
    }

    // Neighbours in a row or column get a level line, even when their middles do not line up.
    private static List<Point> ConnectDirectly(BoardItem from, BoardItem to)
    {
        const double smallestOverlap = 24;
        Rect fromBounds = BoundsOf(from);
        Rect toBounds = BoundsOf(to);
        Point fromCenter = CenterOf(fromBounds);
        Point toCenter = CenterOf(toBounds);

        double top = Math.Max(fromBounds.Top, toBounds.Top);
        double bottom = Math.Min(fromBounds.Bottom, toBounds.Bottom);
        double left = Math.Max(fromBounds.Left, toBounds.Left);
        double right = Math.Min(fromBounds.Right, toBounds.Right);
        if (bottom - top >= smallestOverlap && right < left)
        {
            fromCenter.Y = toCenter.Y = (top + bottom) / 2;
        }
        else if (right - left >= smallestOverlap && bottom < top)
        {
            fromCenter.X = toCenter.X = (left + right) / 2;
        }

        return
        [
            LeaveTowards(fromBounds, from.Kind, toCenter, fromCenter),
            LeaveTowards(toBounds, to.Kind, fromCenter, toCenter)
        ];
    }

    private static Point LeaveTowards(Rect bounds, BoardItemKind kind, Point target, Point? start = null)
    {
        Point origin = start ?? CenterOf(bounds);
        Vector direction = target - origin;
        if (direction.Length < 0.001)
        {
            return origin;
        }
        direction.Normalize();

        // Walking outwards works for every outline without separate maths for each.
        Geometry outline = BuildOutline(kind, bounds);
        double inside = 0;
        double outside = bounds.Width + bounds.Height;
        for (int step = 0; step < 24; step += 1)
        {
            double middle = (inside + outside) / 2;
            if (outline.FillContains(origin + (direction * middle)))
            {
                inside = middle;
            }
            else
            {
                outside = middle;
            }
        }
        return origin + (direction * (outside + GapBeforeItem));
    }

    // ── Outlines ──────────────────────────────────────────────────────

    public static Geometry BuildOutline(BoardItemKind kind, Rect bounds)
    {
        Point center = CenterOf(bounds);
        return kind switch
        {
            BoardItemKind.Ellipse => new EllipseGeometry(bounds),
            BoardItemKind.Triangle => BuildPolygon([new(center.X, bounds.Top), bounds.BottomRight, bounds.BottomLeft]),
            BoardItemKind.Diamond => BuildPolygon([new(center.X, bounds.Top), new(bounds.Right, center.Y), new(center.X, bounds.Bottom), new(bounds.Left, center.Y)]),
            BoardItemKind.Star => BuildPolygon(Enumerable.Range(0, 10).Select(index =>
            {
                double angle = (-Math.PI / 2) + (index * Math.PI / 5);
                double reach = index % 2 == 0 ? 0.5 : 0.21;
                return new Point(center.X + (bounds.Width * reach * Math.Cos(angle)), center.Y + (bounds.Height * reach * Math.Sin(angle)));
            })),
            _ => new RectangleGeometry(bounds, 10, 10)
        };
    }

    public static PathGeometry BuildPolygon(IEnumerable<Point> corners, bool isClosed = true)
    {
        List<Point> points = corners.ToList();
        return points.Count == 0
            ? new PathGeometry()
            : new PathGeometry([new PathFigure(points[0], [new PolyLineSegment(points.Skip(1), isStroked: true)], isClosed)]);
    }

    // A smooth line through every point.
    public static PathGeometry BuildCurve(IReadOnlyList<Point> points)
    {
        if (points.Count < 3)
        {
            return BuildPolygon(points, isClosed: false);
        }

        PathFigure figure = new() { StartPoint = points[0] };
        for (int index = 0; index < points.Count - 1; index += 1)
        {
            Point before = points[Math.Max(index - 1, 0)];
            Point start = points[index];
            Point end = points[index + 1];
            Point after = points[Math.Min(index + 2, points.Count - 1)];
            figure.Segments.Add(new BezierSegment(start + ((end - before) / 6), end - ((after - start) / 6), end, isStroked: true));
        }
        return new PathGeometry([figure]);
    }

    // ── What is under the mouse ───────────────────────────────────────

    public static BoardItem? FindAt(Point point, IReadOnlyList<BoardItem> items, double tolerance)
    {
        // Frames are behind everything else, whatever order they were added in.
        foreach (BoardItem item in items.Reverse().OrderBy(item => item.Kind == BoardItemKind.Frame))
        {
            if (IsHit(item, point, items, tolerance))
            {
                return item;
            }
        }
        return null;
    }

    private static bool IsHit(BoardItem item, Point point, IReadOnlyList<BoardItem> items, double tolerance)
    {
        if (item.IsPath)
        {
            List<Point> route = GetRoute(item, items);
            return Enumerable.Range(0, Math.Max(route.Count - 1, 0)).Any(index => DistanceToSegment(point, route[index], route[index + 1]) <= tolerance + (item.Thickness / 2));
        }

        Rect bounds = GetBounds(item, items);
        bounds.Inflate(tolerance, tolerance);
        if (!bounds.Contains(point))
        {
            return false;
        }

        // The middle of a frame belongs to what is inside it.
        const double frameTitleHeight = 30;
        return item.Kind != BoardItemKind.Frame
            || point.Y < item.Y + frameTitleHeight
            || point.X < item.X + tolerance
            || point.X > item.X + item.Width - tolerance
            || point.Y > item.Y + item.Height - tolerance;
    }

    public static double DistanceToSegment(Point point, Point start, Point end)
    {
        Vector segment = end - start;
        double lengthSquared = segment.LengthSquared;
        double position = lengthSquared == 0 ? 0 : Math.Clamp(((point - start) * segment) / lengthSquared, 0, 1);
        return (point - (start + (segment * position))).Length;
    }

    // ── Helpers ───────────────────────────────────────────────────────

    public static Point CenterOf(Rect bounds) => new(bounds.Left + (bounds.Width / 2), bounds.Top + (bounds.Height / 2));

    private static Rect BoundsOf(BoardItem item) => new(item.X, item.Y, Math.Max(item.Width, 1), Math.Max(item.Height, 1));

    private static BoardItem? Find(string? id, IReadOnlyList<BoardItem> items) =>
        id is null ? null : items.FirstOrDefault(item => item.Id == id && !item.IsPath);
}
