using Clicky.Windows.Contracts;
using Clicky.Windows.Infrastructure;
using Clicky.Windows.Models.Desktop;
using Windows.Media.Control;

namespace Clicky.Windows.Services.Desktop;

public sealed class MediaSessionService : IMediaSessionService
{
    private readonly object heldPlaybackLock = new();
    private List<GlobalSystemMediaTransportControlsSession> heldSessions = [];
    private HashSet<string> sessionIdsThatCannotPause = [];

    public async Task HoldPlaybackAsync(CancellationToken cancellationToken)
    {
        List<GlobalSystemMediaTransportControlsSession> pausedSessions = [];
        HashSet<string> unpausableSessionIds = [];
        foreach (GlobalSystemMediaTransportControlsSession session in await GetPlayingSessionsAsync(cancellationToken))
        {
            bool wasPaused = false;
            try
            {
                wasPaused = await session.TryPauseAsync().AsTask(cancellationToken);
                for (int attempt = 0; attempt < 10 && wasPaused && IsPlaying(session); attempt += 1)
                {
                    await Task.Delay(100, cancellationToken);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                ClickyWindowsLogger.LogException("MediaSessionService.HoldPlaybackAsync", exception);
            }

            if (wasPaused && !IsPlaying(session))
            {
                pausedSessions.Add(session);
            }
            else
            {
                unpausableSessionIds.Add(session.SourceAppUserModelId);
            }
        }

        lock (heldPlaybackLock)
        {
            heldSessions = [.. heldSessions, .. pausedSessions];
            sessionIdsThatCannotPause = unpausableSessionIds;
        }

        ClickyWindowsLogger.Log($"MediaSessionService: paused {pausedSessions.Count} media session(s) while listening, {unpausableSessionIds.Count} could not be paused.");
    }

    public async Task ReleaseHeldPlaybackAsync(bool shouldResume)
    {
        List<GlobalSystemMediaTransportControlsSession> sessionsToResume;
        lock (heldPlaybackLock)
        {
            sessionsToResume = heldSessions;
            heldSessions = [];
        }

        // If the user asked for something else to play, the old video or song should stay paused.
        if (sessionsToResume.Count == 0 || !shouldResume || await HasPlaybackStartedSinceHoldAsync(CancellationToken.None))
        {
            return;
        }

        foreach (GlobalSystemMediaTransportControlsSession session in sessionsToResume)
        {
            try
            {
                bool wasResumed = await session.TryPlayAsync().AsTask();
                ClickyWindowsLogger.Log($"MediaSessionService: resumed {session.SourceAppUserModelId} = {wasResumed}.");
            }
            catch (Exception exception)
            {
                // The app may have been closed in the meantime.
                ClickyWindowsLogger.LogException("MediaSessionService.ReleaseHeldPlaybackAsync", exception);
            }
        }
    }

    public async Task<bool> HasPlaybackStartedSinceHoldAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<GlobalSystemMediaTransportControlsSession> playingSessions = await GetPlayingSessionsAsync(cancellationToken);
        lock (heldPlaybackLock)
        {
            return playingSessions.Any(session => !sessionIdsThatCannotPause.Contains(session.SourceAppUserModelId));
        }
    }

    private static async Task<IReadOnlyList<GlobalSystemMediaTransportControlsSession>> GetPlayingSessionsAsync(CancellationToken cancellationToken)
    {
        try
        {
            GlobalSystemMediaTransportControlsSessionManager manager =
                await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask(cancellationToken);
            return manager.GetSessions().Where(IsPlaying).ToList();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            ClickyWindowsLogger.LogException("MediaSessionService.GetPlayingSessionsAsync", exception);
            return [];
        }
    }

    private static bool IsPlaying(GlobalSystemMediaTransportControlsSession session)
    {
        try
        {
            return session.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        }
        catch
        {
            // The app closed while it was being checked.
            return false;
        }
    }

    private bool IsHeld(string sessionId)
    {
        lock (heldPlaybackLock)
        {
            return heldSessions.Any(session => session.SourceAppUserModelId == sessionId);
        }
    }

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
                        IsPlaying = isPlaying || IsHeld(session.SourceAppUserModelId ?? "")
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
