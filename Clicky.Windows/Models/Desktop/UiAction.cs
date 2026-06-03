namespace Clicky.Windows.Models.Desktop;

public sealed class UiAction
{
    public required string ActionType { get; init; }
    public UiElementLocator? Locator { get; init; }
    public string Text { get; init; } = "";
    public string[] FallbackKeys { get; init; } = [];
}
