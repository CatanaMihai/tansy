using Clicky.Windows.Contracts;
using Clicky.Windows.Infrastructure;
using Clicky.Windows.Models.Desktop;
using Windows.Media.Control;

namespace Clicky.Windows.Services.Desktop;

public sealed class MediaSessionService : IMediaSessionService
{
    public async Task<IReadOnlyList<MediaSessionInfo>> GetActiveSessionsAsync(CancellationToken cancellationToken)
    {
        try
        {
            GlobalSystemMediaTransportControlsSessionManager manager =
                await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask(cancellationToken);

            IReadOnlyList<GlobalSystemMediaTransportControlsSession> sessions = manager.GetSessions();
            List<MediaSessionInfo> result = [];

            foreach (GlobalSystemMediaTransportControlsSession session in sessions)
            {
                try
                {
                    GlobalSystemMediaTransportControlsSessionMediaProperties props =
                        await session.TryGetMediaPropertiesAsync().AsTask(cancellationToken);

                    GlobalSystemMediaTransportControlsSessionPlaybackInfo playback = session.GetPlaybackInfo();
                    bool isPlaying = playback.PlaybackStatus ==
                        GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;

                    result.Add(new MediaSessionInfo
                    {
                        AppName = session.SourceAppUserModelId ?? "Unknown",
                        SessionId = session.SourceAppUserModelId ?? Guid.NewGuid().ToString(),
                        Title = props.Title,
                        Artist = props.Artist,
                        IsPlaying = isPlaying
                    });
                }
                catch (Exception ex)
                {
                    ClickyWindowsLogger.LogException("MediaSessionService.GetActiveSessionsAsync.session", ex);
                }
            }

            return result;
        }
        catch (Exception ex)
        {
            ClickyWindowsLogger.LogException("MediaSessionService.GetActiveSessionsAsync", ex);
            return [];
        }
    }

    public async Task<bool> PlayPauseAsync(string? sessionId, CancellationToken cancellationToken)
    {
        GlobalSystemMediaTransportControlsSession? session = await FindSessionAsync(sessionId, cancellationToken);
        if (session is null)
        {
            return false;
        }

        try
        {
            return await session.TryTogglePlayPauseAsync().AsTask(cancellationToken);
        }
        catch (Exception ex)
        {
            ClickyWindowsLogger.LogException("MediaSessionService.PlayPauseAsync", ex);
            return false;
        }
    }

    public async Task<bool> NextTrackAsync(string? sessionId, CancellationToken cancellationToken)
    {
        GlobalSystemMediaTransportControlsSession? session = await FindSessionAsync(sessionId, cancellationToken);
        if (session is null)
        {
            return false;
        }

        try
        {
            return await session.TrySkipNextAsync().AsTask(cancellationToken);
        }
        catch (Exception ex)
        {
            ClickyWindowsLogger.LogException("MediaSessionService.NextTrackAsync", ex);
            return false;
        }
    }

    public async Task<bool> PreviousTrackAsync(string? sessionId, CancellationToken cancellationToken)
    {
        GlobalSystemMediaTransportControlsSession? session = await FindSessionAsync(sessionId, cancellationToken);
        if (session is null)
        {
            return false;
        }

        try
        {
            return await session.TrySkipPreviousAsync().AsTask(cancellationToken);
        }
        catch (Exception ex)
        {
            ClickyWindowsLogger.LogException("MediaSessionService.PreviousTrackAsync", ex);
            return false;
        }
    }

    private static async Task<GlobalSystemMediaTransportControlsSession?> FindSessionAsync(
        string? sessionId,
        CancellationToken cancellationToken)
    {
        try
        {
            GlobalSystemMediaTransportControlsSessionManager manager =
                await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask(cancellationToken);

            IReadOnlyList<GlobalSystemMediaTransportControlsSession> sessions = manager.GetSessions();

            if (sessionId is null)
            {
                return manager.GetCurrentSession() ?? sessions.FirstOrDefault();
            }

            return sessions.FirstOrDefault(s =>
                string.Equals(s.SourceAppUserModelId, sessionId, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex)
        {
            ClickyWindowsLogger.LogException("MediaSessionService.FindSessionAsync", ex);
            return null;
        }
    }
}
