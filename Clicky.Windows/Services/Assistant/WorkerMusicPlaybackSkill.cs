using Clicky.Windows.Contracts;
using Clicky.Windows.Models.Desktop;
using Clicky.Windows.Models.Memory;

namespace Clicky.Windows.Services.Assistant;

public sealed class WorkerMusicPlaybackSkill : IMusicPlaybackSkill
{
    public bool TryBuildPlan(
        string normalizedTranscript,
        DesktopObservation observation,
        LongTermMemory longTermMemory,
        out DesktopActionPlan desktopActionPlan,
        out string spokenResponse,
        out string skillSummary)
    {
        desktopActionPlan = DesktopActionPlan.Empty;
        spokenResponse = "";
        skillSummary = "";

        if (TryBuildPlaybackControlPlan(normalizedTranscript, out desktopActionPlan, out spokenResponse, out skillSummary))
        {
            return true;
        }

        if (!LooksLikeMusicPlayRequest(normalizedTranscript))
        {
            return false;
        }

        string preferredSource = ResolvePreferredMusicSource(normalizedTranscript, longTermMemory);
        string query = ExtractMusicQuery(normalizedTranscript, preferredSource);

        if (preferredSource == "apple music")
        {
            desktopActionPlan = new DesktopActionPlan
            {
                Actions =
                [
                    new DesktopAction
                    {
                        ActionType = DesktopActionType.play_media_query,
                        Target = new DesktopActionTarget
                        {
                            Kind = TargetKind.app,
                            AppName = "apple music"
                        },
                        Query = query,
                        SuccessCheck = "apple music playback started"
                    }
                ],
                SuccessChecks = ["apple music playback started"]
            };
            spokenResponse = $"looking for {query} in apple music.";
            skillSummary = "music skill: apple music query";
            return true;
        }

        desktopActionPlan = new DesktopActionPlan
        {
            Actions =
            [
                new DesktopAction
                {
                    ActionType = DesktopActionType.browser_open_youtube_video,
                    Target = new DesktopActionTarget
                    {
                        Kind = TargetKind.app,
                        AppName = ResolveBrowserTarget(longTermMemory, observation, query)
                    },
                    Query = query,
                    SuccessCheck = "youtube playback started"
                }
            ],
            SuccessChecks = ["youtube playback started"]
        };
        spokenResponse = $"playing {query} on youtube.";
        skillSummary = "music skill: youtube first result";
        return true;
    }

    private static bool TryBuildPlaybackControlPlan(
        string normalizedTranscript,
        out DesktopActionPlan desktopActionPlan,
        out string spokenResponse,
        out string skillSummary)
    {
        desktopActionPlan = DesktopActionPlan.Empty;
        spokenResponse = "";
        skillSummary = "";

        if (normalizedTranscript is "pause youtube" or "pause the youtube music" or "resume youtube" or "play youtube")
        {
            desktopActionPlan = BuildMediaTogglePlan("youtube");
            spokenResponse = normalizedTranscript.StartsWith("pause", StringComparison.Ordinal) ? "pausing youtube." : "toggling youtube playback.";
            skillSummary = "music skill: youtube playback toggle";
            return true;
        }

        if (normalizedTranscript is "pause apple music" or "resume apple music" or "play apple music")
        {
            desktopActionPlan = BuildMediaTogglePlan("apple music");
            spokenResponse = normalizedTranscript.StartsWith("pause", StringComparison.Ordinal) ? "pausing apple music." : "toggling apple music playback.";
            skillSummary = "music skill: apple music playback toggle";
            return true;
        }

        return false;
    }

    private static DesktopActionPlan BuildMediaTogglePlan(string appName)
    {
        return new DesktopActionPlan
        {
            Actions =
            [
                new DesktopAction
                {
                    ActionType = DesktopActionType.media_play_pause,
                    Target = new DesktopActionTarget
                    {
                        Kind = TargetKind.app,
                        AppName = appName
                    },
                    SuccessCheck = $"{appName} playback toggled"
                }
            ],
            SuccessChecks = [$"{appName} playback toggled"]
        };
    }

    private static bool LooksLikeMusicPlayRequest(string normalizedTranscript)
    {
        if (!normalizedTranscript.StartsWith("play ", StringComparison.OrdinalIgnoreCase)
            && !normalizedTranscript.StartsWith("put on ", StringComparison.OrdinalIgnoreCase)
            && !normalizedTranscript.StartsWith("start ", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return normalizedTranscript.Contains("music", StringComparison.OrdinalIgnoreCase)
            || normalizedTranscript.Contains("youtube", StringComparison.OrdinalIgnoreCase)
            || normalizedTranscript.Contains("apple music", StringComparison.OrdinalIgnoreCase)
            || normalizedTranscript.Contains("song", StringComparison.OrdinalIgnoreCase)
            || normalizedTranscript.Contains("playlist", StringComparison.OrdinalIgnoreCase)
            || normalizedTranscript.Contains("lofi", StringComparison.OrdinalIgnoreCase)
            || normalizedTranscript.Contains("lo-fi", StringComparison.OrdinalIgnoreCase);
    }

    private static string ResolvePreferredMusicSource(string normalizedTranscript, LongTermMemory longTermMemory)
    {
        if (normalizedTranscript.Contains("youtube", StringComparison.OrdinalIgnoreCase))
        {
            return "youtube";
        }

        if (normalizedTranscript.Contains("apple music", StringComparison.OrdinalIgnoreCase))
        {
            return "apple music";
        }

        if (!string.IsNullOrWhiteSpace(longTermMemory.PreferredMusicSource))
        {
            return longTermMemory.PreferredMusicSource;
        }

        if (!string.IsNullOrWhiteSpace(longTermMemory.PreferredMusicApp))
        {
            if (longTermMemory.PreferredMusicApp.Contains("apple", StringComparison.OrdinalIgnoreCase))
            {
                return "apple music";
            }
        }

        return "youtube";
    }

    private static string ResolveBrowserTarget(LongTermMemory longTermMemory, DesktopObservation observation, string query)
    {
        if (observation.BrowserPage is { } browserPage
            && browserPage.PageUrl.Contains("youtube.com", StringComparison.OrdinalIgnoreCase)
            && observation.ForegroundWindow is not null)
        {
            return observation.ForegroundWindow.ProcessName;
        }

        if (observation.ForegroundWindow is not null
            && LooksLikeBrowserProcess(observation.ForegroundWindow.ProcessName)
            && observation.PreviousExecutionSummary.Contains("youtube", StringComparison.OrdinalIgnoreCase))
        {
            return observation.ForegroundWindow.ProcessName;
        }

        if (!string.IsNullOrWhiteSpace(longTermMemory.PreferredBrowser))
        {
            return longTermMemory.PreferredBrowser;
        }

        BrowserInfo? browser = observation.BrowserCandidates.FirstOrDefault(candidate => candidate.IsDefault)
            ?? observation.BrowserCandidates.FirstOrDefault();
        return browser?.Name ?? "browser";
    }

    private static bool LooksLikeBrowserProcess(string processName)
    {
        string loweredProcessName = processName.ToLowerInvariant();
        return loweredProcessName.Contains("chrome", StringComparison.Ordinal)
            || loweredProcessName.Contains("edge", StringComparison.Ordinal)
            || loweredProcessName.Contains("brave", StringComparison.Ordinal)
            || loweredProcessName.Contains("firefox", StringComparison.Ordinal)
            || loweredProcessName.Contains("opera", StringComparison.Ordinal)
            || loweredProcessName.Contains("vivaldi", StringComparison.Ordinal);
    }

    private static string ExtractMusicQuery(string normalizedTranscript, string preferredSource)
    {
        string cleaned = normalizedTranscript
            .Replace("play", "", StringComparison.OrdinalIgnoreCase)
            .Replace("put on", "", StringComparison.OrdinalIgnoreCase)
            .Replace("start", "", StringComparison.OrdinalIgnoreCase)
            .Replace("on youtube", "", StringComparison.OrdinalIgnoreCase)
            .Replace("in youtube", "", StringComparison.OrdinalIgnoreCase)
            .Replace("on apple music", "", StringComparison.OrdinalIgnoreCase)
            .Replace("in apple music", "", StringComparison.OrdinalIgnoreCase)
            .Trim();

        if (cleaned.StartsWith("some ", StringComparison.OrdinalIgnoreCase))
        {
            cleaned = cleaned[5..].Trim();
        }

        if (string.IsNullOrWhiteSpace(cleaned))
        {
            return preferredSource == "apple music" ? "music" : "music mix";
        }

        return cleaned;
    }
}
