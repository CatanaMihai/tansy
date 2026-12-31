namespace Clicky.Windows.Models;

public sealed class ChatStreamUpdate
{
    public required string FullText { get; init; }

    // True once it is certain that the text is a plain answer and nothing else has to happen first.
    public bool CanBeSpokenNow { get; init; }
    public bool IsSearchingWeb { get; init; }
}
