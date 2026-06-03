using Clicky.Windows.Models.Desktop;

namespace Clicky.Windows.Contracts;

public interface IMediaSessionService
{
    Task<IReadOnlyList<MediaSessionInfo>> GetActiveSessionsAsync(CancellationToken cancellationToken);
    Task<bool> PlayPauseAsync(string? sessionId, CancellationToken cancellationToken);
    Task<bool> NextTrackAsync(string? sessionId, CancellationToken cancellationToken);
    Task<bool> PreviousTrackAsync(string? sessionId, CancellationToken cancellationToken);
}
