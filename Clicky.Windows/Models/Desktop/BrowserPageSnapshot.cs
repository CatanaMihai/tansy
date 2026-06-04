namespace Clicky.Windows.Models.Desktop;

public sealed class BrowserPageSnapshot
{
    public string PageTitle { get; init; } = "";
    public string PageUrl { get; init; } = "";
    public string VisibleTextContent { get; init; } = "";
    public IReadOnlyList<string> HeadingHierarchy { get; init; } = [];
}
