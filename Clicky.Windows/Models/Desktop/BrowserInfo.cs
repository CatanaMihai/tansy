namespace Clicky.Windows.Models.Desktop;

public sealed class BrowserInfo
{
    public required string Name { get; init; }
    public required string ExecutablePath { get; init; }
    public required bool IsDefault { get; init; }
    public bool IsRunning { get; init; }
}
