using Clicky.Windows.Models;
using Clicky.Windows.Models.Desktop;
using Clicky.Windows.Models.Memory;

namespace Clicky.Windows.Models.Assistant;

public sealed class ContextWindowSnapshot
{
    public required string ContextWindowMode { get; init; }
    public required bool ReusedTaskContext { get; init; }
    public required bool TokenSavingModeEnabled { get; init; }
    public required string ConversationSummary { get; init; }
    public required string TokenSavingSummary { get; init; }
    public required string ScreenSelectionMode { get; init; }
    public required IReadOnlyList<ConversationHistoryEntry> ConversationHistory { get; init; }
    public required IReadOnlyList<TurnMemory> RecentTurns { get; init; }
    public required LongTermMemory LongTermMemory { get; init; }
    public required IReadOnlyList<CompanionScreenCapture> SelectedScreenCaptures { get; init; }
}
