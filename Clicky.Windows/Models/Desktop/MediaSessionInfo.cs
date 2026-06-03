namespace Clicky.Windows.Models.Desktop;

public sealed class MediaSessionInfo
{
    public required string AppName { get; init; }
    public required string SessionId { get; init; }
    public string? Title { get; init; }
    public string? Artist { get; init; }
    public bool IsPlaying { get; init; }
}
