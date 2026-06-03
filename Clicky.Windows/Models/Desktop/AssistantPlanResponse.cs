namespace Clicky.Windows.Models.Desktop;

public sealed class AssistantPlanResponse
{
    public required string SpokenResponse { get; init; }
    public required DesktopActionPlan Plan { get; init; }
    public bool NeedsConfirmation { get; init; }
    public string? ConfirmationReason { get; init; }
    public string? PointInstruction { get; init; }
    public string InterpretedUserGoal { get; init; } = "";
    public string ResolvedContextSummary { get; init; } = "";
    public double TargetResolutionConfidence { get; init; } = 0.5;
}
