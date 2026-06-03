namespace Clicky.Windows.Models.Assistant;

public sealed class RuntimeCapabilityProfile
{
    public required string RuntimeMode { get; init; }
    public required string SpeechAccuracyTier { get; init; }
    public required string PlanningQualityTier { get; init; }
    public required string VisionQualityTier { get; init; }
    public required string StructuredPlanningReliability { get; init; }
    public required string RepairStrategy { get; init; }
    public required bool SupportsStreaming { get; init; }
    public required string QualitySummary { get; init; }
}
