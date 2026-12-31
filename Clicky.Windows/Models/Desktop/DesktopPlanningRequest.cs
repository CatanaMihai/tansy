using Clicky.Windows.Models;
using Clicky.Windows.Models.Assistant;
using Clicky.Windows.Models.Memory;

namespace Clicky.Windows.Models.Desktop;

public sealed class DesktopPlanningRequest
{
    public required string TranscriptText { get; init; }
    public required string RawTranscriptText { get; init; }
    public required double TranscriptConfidence { get; init; }
    public required string InterpretedIntentSummary { get; init; }
    public required string ConversationSummary { get; init; }
    public required string ContextWindowMode { get; init; }
    public required string ScreenSelectionMode { get; init; }
    public required bool TokenSavingModeEnabled { get; init; }
    public required bool ReusedTaskContext { get; init; }
    public required DesktopObservation Observation { get; init; }
    public required IReadOnlyList<ConversationHistoryEntry> ConversationHistory { get; init; }
    public required TaskMemory TaskMemory { get; init; }
    public required LongTermMemory LongTermMemory { get; init; }
    public required IReadOnlyList<TurnMemory> RecentTurns { get; init; }
    public required RuntimeCapabilityProfile RuntimeCapabilityProfile { get; init; }
    public required string Model { get; init; }
    public required string PlannerMode { get; init; }
    public string FailedAttemptSummary { get; init; } = "";
    public string StepsSoFar { get; init; } = "";
}
