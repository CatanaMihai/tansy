namespace Tansy.Windows.Models;

public sealed class WindowsAutomationResult
{
    public required bool WasHandled { get; init; }
    public required bool WasSuccessful { get; init; }
    public required string SpokenResponse { get; init; }
}
