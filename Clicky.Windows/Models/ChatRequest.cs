namespace Clicky.Windows.Models;

public sealed class ChatRequest
{
    public required string Model { get; init; }
    public required string SystemPrompt { get; init; }
    public required string UserPrompt { get; init; }
    public required IReadOnlyList<CompanionScreenCapture> ScreenCaptures { get; init; }
    public required IReadOnlyList<ConversationHistoryEntry> ConversationHistory { get; init; }
}
