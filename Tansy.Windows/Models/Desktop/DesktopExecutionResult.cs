namespace Tansy.Windows.Models.Desktop;

public sealed class DesktopExecutionResult
{
    public required bool WasSuccessful { get; init; }
    public required string SpokenOutcome { get; init; }
    public string? FailedActionType { get; init; }
    public string? FailureReason { get; init; }
    // What a search or a file said, for the assistant to read before it answers.
    public string Findings { get; init; } = "";
    public bool NeedsRepair { get; init; }
    public string VerificationSummary { get; init; } = "";
    public IReadOnlyList<string> CompletedActionSummaries { get; init; } = [];
    public string? CurrentTargetApp { get; init; }
    public string? CurrentWorkflowName { get; init; }
    public string? CurrentUiTarget { get; init; }
}
