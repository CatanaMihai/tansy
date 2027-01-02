namespace Tansy.Windows.Models.Board;

// What Tansy wants to draw. While a reply is still arriving, this holds the items so far.
public sealed class BoardDrawing
{
    public string Title { get; init; } = "";
    public bool StartsNewPage { get; init; }
    public bool? IsShown { get; init; }
    public IReadOnlyList<string> ItemsToErase { get; init; } = [];
    public IReadOnlyList<BoardItem> Items { get; init; } = [];
}

// What Tansy is told about the board before answering.
public sealed class BoardContext
{
    public required string Description { get; init; }
    public CompanionScreenCapture? Picture { get; init; }
}
