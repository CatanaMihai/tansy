namespace Clicky.Windows.Models.Desktop;

public sealed class ApplicationWorkflowStep
{
    public required string Description { get; init; }
    public required UiAction UiAction { get; init; }
    public string SuccessCheck { get; init; } = "";
}
