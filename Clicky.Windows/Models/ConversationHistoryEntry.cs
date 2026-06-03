namespace Clicky.Windows.Models;

public sealed class ConversationHistoryEntry
{
    public required string UserPlaceholder { get; init; }
    public required string AssistantResponse { get; init; }
}
