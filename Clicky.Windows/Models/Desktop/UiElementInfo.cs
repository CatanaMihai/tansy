namespace Clicky.Windows.Models.Desktop;

public sealed class UiElementInfo
{
    public required string Name { get; init; }
    public required string ControlType { get; init; }
    public string AutomationId { get; init; } = "";
    public bool IsEnabled { get; init; }
    public bool IsOffscreen { get; init; }
    public string ShortcutHint { get; init; } = "";
    public string ParentName { get; init; } = "";
    public double BoundsLeft { get; init; }
    public double BoundsTop { get; init; }
    public double BoundsWidth { get; init; }
    public double BoundsHeight { get; init; }
}
