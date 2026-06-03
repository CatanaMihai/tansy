namespace Clicky.Windows.Models.Memory;

public sealed class AssistantMemorySnapshot
{
    public TaskMemory CurrentTaskMemory { get; init; } = new();
    public LongTermMemory LongTermMemory { get; init; } = new();
    public IReadOnlyList<TurnMemory> SessionTurns { get; init; } = [];
    public IReadOnlyList<string> ArchivedTaskSummaries { get; init; } = [];
}
