using System.Windows;
using Tansy.Windows.Models.Board;

namespace Tansy.Windows.Services.Board;

// Changes to items. Each returns new items and leaves the old ones alone.
internal static class BoardEditing
{
    public static BoardItem Move(BoardItem item, Vector distance) => item with
    {
        X = item.X + distance.X,
        Y = item.Y + distance.Y,
        Points = item.Points.Count == 0
            ? item.Points
            : item.Points.Select((value, index) => value + (index % 2 == 0 ? distance.X : distance.Y)).ToList()
    };

    public static BoardItem Resize(BoardItem item, Rect from, Rect to)
    {
        if (item.IsPath)
        {
            double scaleX = from.Width < 1 ? 1 : to.Width / from.Width;
            double scaleY = from.Height < 1 ? 1 : to.Height / from.Height;
            return item with
            {
                Points = item.Points.Select((value, index) => index % 2 == 0
                    ? to.X + ((value - from.X) * scaleX)
                    : to.Y + ((value - from.Y) * scaleY)).ToList()
            };
        }

        return BoardItemView.FitToContent(item with { X = to.X, Y = to.Y, Width = to.Width, Height = to.Height, HasChosenWidth = true });
    }

    // An arrow goes with the items it connects.
    public static List<BoardItem> Remove(IReadOnlyList<BoardItem> items, IReadOnlySet<string> ids) =>
        items.Where(item => !ids.Contains(item.Id)
            && !(item.From is not null && ids.Contains(item.From))
            && !(item.To is not null && ids.Contains(item.To))).ToList();

    public static List<BoardItem> Duplicate(IReadOnlyList<BoardItem> items, Vector distance)
    {
        Dictionary<string, string> newIds = items.ToDictionary(item => item.Id, _ => CreateId());
        return items
            .Where(item => (item.From is null || newIds.ContainsKey(item.From)) && (item.To is null || newIds.ContainsKey(item.To)))
            .Select(item => Move(item, distance) with
            {
                Id = newIds[item.Id],
                From = item.From is null ? null : newIds[item.From],
                To = item.To is null ? null : newIds[item.To],
                IsByUser = true
            })
            .ToList();
    }

    // Adds new items and replaces the ones that are already there.
    public static List<BoardItem> Merge(IReadOnlyList<BoardItem> items, IReadOnlyList<BoardItem> changes)
    {
        List<BoardItem> merged = items.ToList();
        foreach (BoardItem change in changes)
        {
            int index = merged.FindIndex(item => item.Id == change.Id);
            if (index >= 0)
            {
                merged[index] = change;
            }
            else
            {
                merged.Add(change);
            }
        }
        return merged;
    }

    public static string CreateId() => $"u{Guid.NewGuid().ToString("N")[..6]}";
}
