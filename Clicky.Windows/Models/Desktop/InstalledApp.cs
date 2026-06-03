namespace Clicky.Windows.Models.Desktop;

public sealed class InstalledApp
{
    public required string DisplayName { get; init; }
    public required string ExecutablePath { get; init; }
    public string? UriScheme { get; init; }
    public IReadOnlyList<string> Aliases { get; init; } = [];
}
