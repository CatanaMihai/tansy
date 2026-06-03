namespace Clicky.Windows.Models.Assistant;

public sealed class SpeechUnderstandingResult
{
    public required string RawTranscript { get; init; }
    public required string NormalizedTranscript { get; init; }
    public required string InterpretedIntentSummary { get; init; }
    public required double Confidence { get; init; }
    public required bool IsLowConfidence { get; init; }
    public required bool LooksActionable { get; init; }
    public required bool ReusesTaskContext { get; init; }
    public required bool IsLikelyAmbientAudio { get; init; }
    public required IReadOnlyList<string> Alternatives { get; init; }
    public required IReadOnlyList<string> LikelyMentionedApps { get; init; }
}
