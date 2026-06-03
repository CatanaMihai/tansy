namespace Clicky.Windows.Models.Desktop;

public sealed class DesktopConfirmationRequest
{
    public required string ActionSummary { get; init; }
    public required string TargetDescription { get; init; }
    public required string Reason { get; init; }
    public required DesktopActionPlan Plan { get; init; }
    public double TranscriptConfidence { get; init; }
}
