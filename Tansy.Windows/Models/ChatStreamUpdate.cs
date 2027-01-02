using Tansy.Windows.Models.Board;

namespace Tansy.Windows.Models;

public sealed class ChatStreamUpdate
{
    public required string FullText { get; init; }

    // True once it is certain that the text is a plain answer and nothing else has to happen first.
    public bool CanBeSpokenNow { get; init; }
    public bool IsSearchingWeb { get; init; }
    // Nothing has arrived yet because the answer deserves some thought.
    public bool IsThinkingLonger { get; init; }
    // No more words will follow, though a note or a drawing still may.
    public bool HasAllWords { get; init; }
    public BoardDrawing? Board { get; init; }
    // What to point at on the board while saying FullText.
    public IReadOnlyList<BoardPointer> Pointers { get; init; } = [];
}
