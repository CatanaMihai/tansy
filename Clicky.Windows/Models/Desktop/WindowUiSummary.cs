namespace Clicky.Windows.Models.Desktop;

public sealed class WindowUiSummary
{
    public required string AppName { get; init; }
    public required string WindowTitle { get; init; }
    public bool HasEditableDocumentSurface { get; init; }
    public bool HasAddressBar { get; init; }
    public bool HasNewTabControl { get; init; }
    public bool HasBlankDocumentControl { get; init; }
    public IReadOnlyList<UiElementInfo> TopLevelActionableElements { get; init; } = [];
    public IReadOnlyList<string> RibbonOrToolbarSummary { get; init; } = [];
    public IReadOnlyList<string> KnownWorkflowStates { get; init; } = [];
}
