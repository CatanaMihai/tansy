namespace Clicky.Windows.Models.Desktop;

public sealed class UiElementLocator
{
    public string AppName { get; init; } = "";
    public string WindowTitle { get; init; } = "";
    public string AncestorWindowTitle { get; init; } = "";
    public string ElementName { get; init; } = "";
    public string AutomationId { get; init; } = "";
    public string ControlType { get; init; } = "";
    public bool AllowPartialNameMatch { get; init; } = true;
}
