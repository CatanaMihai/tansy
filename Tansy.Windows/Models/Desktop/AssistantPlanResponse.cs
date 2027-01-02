using Tansy.Windows.Models.Board;
using Tansy.Windows.Models.Progress;

namespace Tansy.Windows.Models.Desktop;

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

    // True when the words were background noise or not meant for Tansy.
    public bool ShouldIgnore { get; init; }
    // True when the task needs another screenshot after these actions, to carry on or to check.
    public bool NeedsAnotherLook { get; init; }
    // A question about something current that has to be looked up on the web first.
    public string LookUpQuestion { get; init; } = "";
    public string NoteTitle { get; init; } = "";
    public string NoteContent { get; init; } = "";
    public ProgressChanges? Progress { get; init; }
    public BoardDrawing? Board { get; init; }
    public IReadOnlyList<string> FactsToRemember { get; init; } = [];
    public IReadOnlyList<string> FactsToForget { get; init; } = [];
}
