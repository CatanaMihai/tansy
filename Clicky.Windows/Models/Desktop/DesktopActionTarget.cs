namespace Clicky.Windows.Models.Desktop;

public sealed class DesktopActionTarget
{
    public required TargetKind Kind { get; init; }
    public string? AppName { get; init; }
    public string? WindowTitle { get; init; }
    public string? ProcessName { get; init; }
    public long? WindowHandleHint { get; init; }
    public string? AutomationId { get; init; }
    public string? ElementName { get; init; }
    public string? ControlType { get; init; }
    public string? AncestorWindowTitle { get; init; }
    public string? AppWorkflowName { get; init; }
}
