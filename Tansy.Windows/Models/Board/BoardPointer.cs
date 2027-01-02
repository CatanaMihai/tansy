namespace Tansy.Windows.Models.Board;

// Something on the board that Tansy points at while saying the words at this position. Detail is a
// letter or word in the item, or "x,y" on the axes of a graph. Empty means the item as a whole.
// Instead of an item it can name a picture of the screen, such as screen1 or close-up, with "x,y" in the picture of it
// and the name of what is there.
public sealed record BoardPointer(int Position, string ItemId, string Detail)
{
    public bool IsOnScreen => ItemId.StartsWith("screen", StringComparison.OrdinalIgnoreCase) || ItemId.Equals("close-up", StringComparison.OrdinalIgnoreCase);
}
