namespace Clicky.Windows.Models.Desktop;

public sealed class AssistantRepairRequest
{
    public required string OriginalTranscript { get; init; }
    public required string FailureReason { get; init; }
    public required DesktopObservation RefreshedObservation { get; init; }
}
