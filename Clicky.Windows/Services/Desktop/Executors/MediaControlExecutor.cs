using System.Diagnostics;
using System.IO;
using System.Web;
using Clicky.Windows.Contracts;
using Clicky.Windows.Infrastructure;
using Clicky.Windows.Models.Desktop;

namespace Clicky.Windows.Services.Desktop.Executors;

public sealed class MediaControlExecutor
{
    private readonly IMediaSessionService mediaSessionService;
    private readonly IInstalledAppCatalogService installedAppCatalogService;

    public MediaControlExecutor(
        IMediaSessionService mediaSessionService,
        IInstalledAppCatalogService installedAppCatalogService)
    {
        this.mediaSessionService = mediaSessionService;
        this.installedAppCatalogService = installedAppCatalogService;
    }

    public async Task<DesktopExecutionResult> PlayPauseAsync(
        DesktopAction action,
        DesktopObservation observation,
        CancellationToken cancellationToken)
    {
        ClickyWindowsLogger.Log($"MediaControlExecutor: play/pause target='{action.Target?.AppName}', sessions=[{string.Join(", ", observation.ActiveMediaSessions.Select(s => s.AppName))}]");

        if (!TryResolveTargetSession(action, observation.ActiveMediaSessions, out MediaSessionInfo? session, out string failure))
        {
            return Fail(action, failure);
        }

        ClickyWindowsLogger.Log($"MediaControlExecutor: resolved session '{session?.SessionId ?? "(current)"}'.");

        bool success = await mediaSessionService.PlayPauseAsync(session?.SessionId, cancellationToken);
        if (!success)
        {
            return Fail(action, "i couldn't reach an active media session to control.");
        }

        string friendly = FriendlyAppName(session, observation.ActiveMediaSessions);
        // A toggle either resumed or paused; phrase it neutrally but truthfully.
        bool wasPlaying = session?.IsPlaying ?? observation.ActiveMediaSessions.FirstOrDefault()?.IsPlaying ?? false;
        return Success(wasPlaying ? $"paused {friendly}." : $"playing {friendly}.");
    }

    public async Task<DesktopExecutionResult> NextTrackAsync(
        DesktopAction action,
        DesktopObservation observation,
        CancellationToken cancellationToken)
    {
        if (!TryResolveTargetSession(action, observation.ActiveMediaSessions, out MediaSessionInfo? session, out string failure))
        {
            return Fail(action, failure);
        }

        bool success = await mediaSessionService.NextTrackAsync(session?.SessionId, cancellationToken);
        return success
            ? Success($"skipped to the next track on {FriendlyAppName(session, observation.ActiveMediaSessions)}.")
            : Fail(action, "i couldn't skip — no controllable media session was found.");
    }

    public async Task<DesktopExecutionResult> PreviousTrackAsync(
        DesktopAction action,
        DesktopObservation observation,
        CancellationToken cancellationToken)
    {
        if (!TryResolveTargetSession(action, observation.ActiveMediaSessions, out MediaSessionInfo? session, out string failure))
        {
            return Fail(action, failure);
        }

        bool success = await mediaSessionService.PreviousTrackAsync(session?.SessionId, cancellationToken);
        return success
            ? Success($"went back a track on {FriendlyAppName(session, observation.ActiveMediaSessions)}.")
            : Fail(action, "i couldn't go back — no controllable media session was found.");
    }

    public async Task<DesktopExecutionResult> PlayMediaQueryAsync(
        DesktopAction action,
        DesktopObservation observation,
        CancellationToken cancellationToken)
    {
        string query = action.Query ?? "";
        string? targetApp = action.Target?.AppName;

        if (string.IsNullOrWhiteSpace(query))
        {
            return Fail(action, "no media query was provided.");
        }

        // Resolve the target music app from the FULL catalog (Spotify, Apple Music, etc.)
        InstalledApp? mediaApp = await ResolveMediaAppAsync(targetApp, observation, cancellationToken);

        if (mediaApp?.UriScheme == "music://")
        {
            return await PlayInAppleMusicAsync(action, query, cancellationToken);
        }

        // Build a deep-link search URI when we know the app's scheme.
        string? searchUri = BuildSearchUri(mediaApp, query);

        if (searchUri is not null)
        {
            try
            {
                Process.Start(new ProcessStartInfo { FileName = searchUri, UseShellExecute = true });
                ClickyWindowsLogger.Log($"MediaControlExecutor: launched search URI '{searchUri}'.");

                string appLabel = (mediaApp?.DisplayName ?? targetApp ?? "your music app").ToLowerInvariant();
                await Task.Delay(2500, cancellationToken);

                IReadOnlyList<MediaSessionInfo> refreshedSessions = await mediaSessionService.GetActiveSessionsAsync(cancellationToken);
                MediaSessionInfo? targetedSession = string.IsNullOrWhiteSpace(targetApp)
                    ? refreshedSessions.FirstOrDefault()
                    : FindSessionForApp(targetApp, refreshedSessions);

                if (targetedSession is null)
                {
                    return Fail(action, $"i opened {appLabel} search for '{query}', but couldn't find a playable session yet.");
                }

                bool playPauseSent = await mediaSessionService.PlayPauseAsync(targetedSession.SessionId, cancellationToken);
                if (!playPauseSent)
                {
                    return Fail(action, $"i opened {appLabel} search for '{query}', but couldn't start playback.");
                }

                await Task.Delay(1200, cancellationToken);
                IReadOnlyList<MediaSessionInfo> verifiedSessions = await mediaSessionService.GetActiveSessionsAsync(cancellationToken);
                MediaSessionInfo? verifiedSession = FindSessionForApp(targetApp ?? appLabel, verifiedSessions);

                if (verifiedSession is null || !verifiedSession.IsPlaying)
                {
                    return Fail(action, $"i opened {appLabel} search for '{query}', but nothing started playing yet.");
                }

                return Success($"playing '{query}' in {appLabel}.");
            }
            catch (Exception ex)
            {
                ClickyWindowsLogger.LogException("MediaControlExecutor.PlayMediaQuery.SearchUri", ex);
            }
        }

        // If the app is known but has no URI scheme, just launch its executable.
        if (mediaApp is not null && !string.IsNullOrWhiteSpace(mediaApp.ExecutablePath))
        {
            try
            {
                Process.Start(new ProcessStartInfo { FileName = mediaApp.ExecutablePath, UseShellExecute = true });
                return Success($"opened {mediaApp.DisplayName.ToLowerInvariant()} — searching for '{query}'.");
            }
            catch (Exception ex)
            {
                ClickyWindowsLogger.LogException("MediaControlExecutor.PlayMediaQuery.Exe", ex);
            }
        }

        // Last resort: YouTube search in the browser. Be honest that we fell back
        // rather than claiming we used the requested app.
        string youtubeUrl = $"https://www.youtube.com/results?search_query={Uri.EscapeDataString(query)}";
        try
        {
            Process.Start(new ProcessStartInfo { FileName = youtubeUrl, UseShellExecute = true });
            string fallbackPrefix = string.IsNullOrWhiteSpace(targetApp)
                ? ""
                : $"i couldn't reach {FriendlyTargetName(targetApp)}, so ";
            return Success($"{fallbackPrefix}searching youtube for '{query}'.");
        }
        catch (Exception ex)
        {
            ClickyWindowsLogger.LogException("MediaControlExecutor.PlayMediaQuery.YouTube", ex);
            return Fail(action, "i couldn't start playback.");
        }
    }

    private static async Task<DesktopExecutionResult> PlayInAppleMusicAsync(
        DesktopAction action,
        string query,
        CancellationToken cancellationToken)
    {
        try
        {
            // Starts Apple Music if needed, and brings it to the front.
            Process.Start(new ProcessStartInfo { FileName = "music://music.apple.com/search", UseShellExecute = true });
            await Task.Delay(800, cancellationToken);

            string? nowPlaying = await AppleMusicPlaybackController.SearchAndPlayAsync(query, cancellationToken);
            return nowPlaying is null
                ? Fail(action, $"i searched apple music for {query}, but couldn't start it playing.")
                : Success($"playing {nowPlaying}.");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            ClickyWindowsLogger.LogException("MediaControlExecutor.PlayInAppleMusicAsync", exception);
            return Fail(action, $"i couldn't get apple music to play {query}.");
        }
    }

    private async Task<InstalledApp?> ResolveMediaAppAsync(
        string? targetApp,
        DesktopObservation observation,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(targetApp))
        {
            return null;
        }

        InstalledApp? match = observation.InstalledAppMatches.FirstOrDefault(a =>
            a.DisplayName.Contains(targetApp, StringComparison.OrdinalIgnoreCase)
            || a.Aliases.Any(al => al.Contains(targetApp, StringComparison.OrdinalIgnoreCase)));
        if (match is not null)
        {
            return match;
        }

        try
        {
            IReadOnlyList<InstalledApp> matches = await installedAppCatalogService.FindMatchingAppsAsync(targetApp, cancellationToken);
            return matches.FirstOrDefault();
        }
        catch (Exception ex)
        {
            ClickyWindowsLogger.LogException("MediaControlExecutor.ResolveMediaAppAsync", ex);
            return null;
        }
    }

    private static string? BuildSearchUri(InstalledApp? mediaApp, string query)
    {
        if (mediaApp?.UriScheme is null)
        {
            return null;
        }

        return mediaApp.UriScheme.TrimEnd(':') switch
        {
            "spotify" => $"spotify:search:{Uri.EscapeDataString(query)}",
            _ => mediaApp.UriScheme + Uri.EscapeDataString(query)
        };
    }

    // Resolve which media session to control. When the user named an app (e.g.
    // "apple music") we MUST control that app's session — never silently fall back
    // to a different app's session (which previously caused "playing apple music"
    // to actually toggle YouTube). When no app is named, target the current session.
    private static bool TryResolveTargetSession(
        DesktopAction action,
        IReadOnlyList<MediaSessionInfo> sessions,
        out MediaSessionInfo? session,
        out string failureMessage)
    {
        session = null;
        failureMessage = "";

        string? targetApp = action.Target?.AppName;
        if (string.IsNullOrWhiteSpace(targetApp))
        {
            // No specific app requested — control whatever is currently active.
            session = null; // null sessionId => MediaSessionService uses current session
            if (sessions.Count == 0)
            {
                failureMessage = "there's no music or media playing right now.";
                return false;
            }
            return true;
        }

        session = FindSessionForApp(targetApp, sessions);
        if (session is null)
        {
            failureMessage = $"i couldn't find an active {FriendlyTargetName(targetApp)} session — it may not be playing yet.";
            return false;
        }

        return true;
    }

    private static MediaSessionInfo? FindSessionForApp(string targetApp, IReadOnlyList<MediaSessionInfo> sessions)
    {
        string[] targetTokens = ExpandAppAliases(Normalize(targetApp));

        foreach (MediaSessionInfo candidate in sessions)
        {
            string appNorm = Normalize(candidate.AppName);
            if (string.IsNullOrEmpty(appNorm))
            {
                continue;
            }

            if (targetTokens.Any(token => appNorm.Contains(token) || token.Contains(appNorm)))
            {
                return candidate;
            }
        }

        return null;
    }

    private static string Normalize(string? value) =>
        new(( value ?? "").ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    // Map a spoken app name to the substrings that may appear in a session's
    // AppUserModelId. Apple Music's AUMID is e.g. "AppleInc.AppleMusicWin_..." and
    // browser/YouTube sessions report the browser process name.
    private static string[] ExpandAppAliases(string normalizedTarget) => normalizedTarget switch
    {
        "applemusic" or "itunes" or "music" => ["applemusic", "itunes"],
        "spotify" => ["spotify"],
        "youtube" or "browser" or "web" or "video" => ["brave", "chrome", "msedge", "edge", "firefox", "opera", "vivaldi", "youtube"],
        "brave" => ["brave"],
        "chrome" or "googlechrome" => ["chrome"],
        "edge" or "microsoftedge" or "msedge" => ["msedge", "edge"],
        "firefox" => ["firefox"],
        _ => [normalizedTarget]
    };

    private static string FriendlyAppName(MediaSessionInfo? session, IReadOnlyList<MediaSessionInfo> sessions)
    {
        MediaSessionInfo? resolved = session ?? sessions.FirstOrDefault();
        if (resolved is null)
        {
            return "your media";
        }

        return FriendlyFromAumid(resolved.AppName);
    }

    private static string FriendlyFromAumid(string appUserModelId)
    {
        string norm = Normalize(appUserModelId);
        if (norm.Contains("applemusic") || norm.Contains("itunes"))
        {
            return "apple music";
        }
        if (norm.Contains("spotify"))
        {
            return "spotify";
        }
        if (norm.Contains("brave") || norm.Contains("chrome") || norm.Contains("msedge") || norm.Contains("edge") || norm.Contains("firefox"))
        {
            return "the browser";
        }
        return "your media";
    }

    private static string FriendlyTargetName(string targetApp)
    {
        string norm = Normalize(targetApp);
        if (norm.Contains("applemusic") || norm.Contains("itunes"))
        {
            return "apple music";
        }
        if (norm.Contains("spotify"))
        {
            return "spotify";
        }
        if (norm is "youtube" or "browser")
        {
            return "browser";
        }
        return targetApp.ToLowerInvariant();
    }

    private static DesktopExecutionResult Success(string message) =>
        new() { WasSuccessful = true, SpokenOutcome = message };

    private static DesktopExecutionResult Fail(DesktopAction action, string message) =>
        new()
        {
            WasSuccessful = false,
            SpokenOutcome = message,
            FailedActionType = action.ActionType.ToString(),
            FailureReason = message,
            NeedsRepair = false
        };
}
