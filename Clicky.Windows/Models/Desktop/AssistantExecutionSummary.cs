namespace Clicky.Windows.Models.Desktop;

public sealed class AssistantExecutionSummary
{
    public required string SpokenOutcome { get; init; }
    public required bool WasSuccessful { get; init; }
    public required string VerificationSummary { get; init; }
}
