using System.Windows;
using Tansy.Windows.Models.Board;

namespace Tansy.Windows.Services.Board;

// Tansy plans a drawing without knowing exactly how tall a formula or table will be. When one turns
// out taller than planned, everything planned below it moves down by the same amount.
internal sealed class BoardSpacing
{
    private const double SmallestGap = 14;
    // More than this was on purpose, such as a label on a picture.
    private const double LargestAccident = 160;

    private readonly List<BoardItem> wordsAbove = [];
    private readonly List<(double PlannedY, double Extra)> shifts = [];

    public BoardItem Place(BoardItem planned)
    {
        double plannedY = planned.Points.Count > 1 ? planned.Points.Where((_, index) => index % 2 == 1).Min() : planned.Y;
        BoardItem placed = MoveDown(planned, plannedY);
        if (planned.IsPath || planned.Kind == BoardItemKind.Frame)
        {
            return placed;
        }

        Rect bounds = BoundsOf(placed);
        double extra = wordsAbove.Select(above => FindMissingSpace(BoundsOf(above), bounds)).DefaultIfEmpty().Max();
        if (extra > 0)
        {
            shifts.Add((plannedY, extra));
            placed = MoveDown(planned, plannedY);
        }
        if (placed.Kind is BoardItemKind.Text or BoardItemKind.Table)
        {
            wordsAbove.Add(placed);
        }
        return placed;
    }

    private BoardItem MoveDown(BoardItem item, double plannedY)
    {
        double distance = shifts.Where(shift => plannedY >= shift.PlannedY).Sum(shift => shift.Extra);
        return distance > 0 ? BoardEditing.Move(item, new Vector(0, distance)) : item;
    }

    private static double FindMissingSpace(Rect above, Rect below)
    {
        bool isBelow = below.Top > above.Top + (Math.Min(above.Height, 40) / 2) && below.Bottom > above.Bottom;
        bool sharesColumn = Math.Min(above.Right, below.Right) - Math.Max(above.Left, below.Left) > 4;
        double overlap = above.Bottom - below.Top;
        return isBelow && sharesColumn && overlap is > 0 and < LargestAccident ? overlap + SmallestGap : 0;
    }

    private static Rect BoundsOf(BoardItem item) => new(item.X, item.Y, Math.Max(item.Width, 1), Math.Max(item.Height, 1));
}
