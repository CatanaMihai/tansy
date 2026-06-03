namespace Clicky.Windows.Models.Desktop;

public sealed class UiActionResult
{
    public required bool WasSuccessful { get; init; }
    public string Message { get; init; } = "";
    public string VerificationHint { get; init; } = "";
    public UiElementInfo? MatchedElement { get; init; }
}
