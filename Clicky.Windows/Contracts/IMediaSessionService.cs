using Clicky.Windows.Models.Desktop;

namespace Clicky.Windows.Contracts;

public interface IMediaSessionService
{
    Task<IReadOnlyList<MediaSessionInfo>> GetActiveSessionsAsync(CancellationToken cancellationToken);
    Task<bool> PlayPauseAsync(string? sessionId, CancellationToken cancellationToken);
    Task<bool> NextTrackAsync(string? sessionId, CancellationToken cancellationToken);
    Task<bool> PreviousTrackAsync(string? sessionId, CancellationToken cancellationToken);

    // Pauses whatever is playing so the microphone only picks up the user. Held sessions are
    // still reported as playing, because the pause is Clicky's and not the user's.
    Task HoldPlaybackAsync(CancellationToken cancellationToken);
    Task ReleaseHeldPlaybackAsync(bool shouldResume);
    Task<bool> HasPlaybackStartedSinceHoldAsync(CancellationToken cancellationToken);
}
