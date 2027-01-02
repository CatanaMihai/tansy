namespace Tansy.Windows.Models.Memory;

public sealed class AssistantMemorySnapshot
{
    public TaskMemory CurrentTaskMemory { get; init; } = new();
    public LongTermMemory LongTermMemory { get; init; } = new();
    public IReadOnlyList<TurnMemory> SessionTurns { get; init; } = [];
    // So that a conversation carries on after Tansy restarts.
    public IReadOnlyList<ConversationHistoryEntry> RecentConversation { get; init; } = [];
    public DateTimeOffset LastTalkedAt { get; init; }
    public IReadOnlyList<string> ArchivedTaskSummaries { get; init; } = [];
}
