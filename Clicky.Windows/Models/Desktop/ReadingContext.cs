namespace Clicky.Windows.Models.Desktop;

// What the user is reading right now, so that "explain this" has something to refer to.
public sealed class ReadingContext
{
    public WindowInfo? Window { get; init; }
    public CompanionScreenCapture? CloseUp { get; init; }
    public string SelectedText { get; init; } = "";
    public string TextUnderMouse { get; init; } = "";
    public string VisibleText { get; init; } = "";
    public string PageUrl { get; init; } = "";
    public string MousePosition { get; init; } = "";
}
