using System.Text.Json.Serialization;

namespace Tansy.Windows.Models.Board;

public sealed class BoardPage
{
    private const int MaximumUndoSteps = 100;
    private readonly List<IReadOnlyList<BoardItem>> undoSteps = [];
    private readonly Stack<IReadOnlyList<BoardItem>> redoSteps = new();

    public string Title { get; set; } = "";
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;
    public IReadOnlyList<BoardItem> Items { get; set; } = [];

    [JsonIgnore] public bool IsBlank => Items.Count == 0 && Title.Length == 0;
    [JsonIgnore] public bool CanUndo => undoSteps.Count > 0;
    [JsonIgnore] public bool CanRedo => redoSteps.Count > 0;

    public void RememberForUndo(IReadOnlyList<BoardItem> items)
    {
        undoSteps.Add(items);
        if (undoSteps.Count > MaximumUndoSteps)
        {
            undoSteps.RemoveAt(0);
        }
        redoSteps.Clear();
    }

    public void Undo()
    {
        redoSteps.Push(Items);
        Items = undoSteps[^1];
        undoSteps.RemoveAt(undoSteps.Count - 1);
    }

    public void Redo()
    {
        undoSteps.Add(Items);
        Items = redoSteps.Pop();
    }
}
