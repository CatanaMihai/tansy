namespace Clicky.Windows.Models.Memory;

public sealed class TurnMemory
{
    public required DateTimeOffset Timestamp { get; init; }
    public required string RawTranscript { get; init; }
    public required string NormalizedTranscript { get; init; }
    public required string InterpretedIntentSummary { get; init; }
    public required double TranscriptConfidence { get; init; }
    public required IReadOnlyList<string> ScreenLabels { get; init; }
    public required IReadOnlyList<string> PlannedActions { get; init; }
    public required string OutcomeSummary { get; init; }
    public required bool WasSuccessful { get; init; }
}
