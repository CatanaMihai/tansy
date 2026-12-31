using Clicky.Windows.Contracts;
using Clicky.Windows.Models.Assistant;
using Clicky.Windows.Models.Desktop;
using Clicky.Windows.Models.Memory;

namespace Clicky.Windows.Services.Assistant;

public sealed class IntentGateService : IIntentGateService
{
    private readonly IMusicPlaybackSkill musicPlaybackSkill;
    private readonly ICalendarReadService calendarReadService;
    private readonly IEmailReadService emailReadService;
    private readonly ILearningSkill learningSkill;
    private readonly IPageStudySkill pageStudySkill;

    public IntentGateService(
        IMusicPlaybackSkill initializedMusicPlaybackSkill,
        ICalendarReadService initializedCalendarReadService,
        IEmailReadService initializedEmailReadService,
        ILearningSkill initializedLearningSkill,
        IPageStudySkill initializedPageStudySkill)
    {
        musicPlaybackSkill = initializedMusicPlaybackSkill;
        calendarReadService = initializedCalendarReadService;
        emailReadService = initializedEmailReadService;
        learningSkill = initializedLearningSkill;
        pageStudySkill = initializedPageStudySkill;
    }

    public async Task<IntentGateDecision> EvaluateAsync(
        SpeechUnderstandingResult speechUnderstandingResult,
        DesktopObservation observation,
        TaskMemory taskMemory,
        LongTermMemory longTermMemory,
        bool isContinuousConversationRunning,
        CancellationToken cancellationToken)
    {
        if (ShouldIgnoreAmbientTurn(speechUnderstandingResult, observation))
        {
            return new IntentGateDecision
            {
                ShouldSkipAnthropic = true,
                LocalOnlyResponse = "i heard background audio, but not a clear command, so i didn't send anything.",
                GatingSummary = "ambient audio gate",
                TokenSavingSummary = "anthropic skipped for likely background music or ambient speech.",
                ContextWindowMode = "ambient_audio_suppressed"
            };
        }

        ConnectorReadResult calendarResult = await calendarReadService.ReadAsync(
            speechUnderstandingResult.NormalizedTranscript,
            cancellationToken);
        if (calendarResult.WasHandled)
        {
            return BuildConnectorDecision("calendar_read_skill", calendarResult);
        }

        ConnectorReadResult emailResult = await emailReadService.ReadAsync(
            speechUnderstandingResult.NormalizedTranscript,
            cancellationToken);
        if (emailResult.WasHandled)
        {
            return BuildConnectorDecision("email_read_skill", emailResult);
        }

        ConnectorReadResult studyResult = await pageStudySkill.HandleAsync(
            speechUnderstandingResult.NormalizedTranscript,
            observation,
            cancellationToken);
        if (studyResult.WasHandled)
        {
            return BuildConnectorDecision("page_study_skill", studyResult);
        }

        ConnectorReadResult learningResult = await learningSkill.HandleAsync(
            speechUnderstandingResult.NormalizedTranscript,
            cancellationToken);
        if (learningResult.WasHandled)
        {
            return BuildConnectorDecision("learning_skill", learningResult);
        }

        if (musicPlaybackSkill.TryBuildPlan(
            speechUnderstandingResult.NormalizedTranscript,
            observation,
            longTermMemory,
            out DesktopActionPlan musicPlan,
            out string musicResponse,
            out string musicSkillSummary))
        {
            return new IntentGateDecision
            {
                ShouldSkipAnthropic = true,
                LocalOnlyResponse = musicResponse,
                LocalActionPlan = musicPlan,
                GatingSummary = musicSkillSummary,
                TokenSavingSummary = "anthropic skipped for deterministic music skill routing.",
                ContextWindowMode = isContinuousConversationRunning ? "continuous_music_skill" : "music_skill",
                AppliedSkillName = musicSkillSummary
            };
        }

        if (TryBuildDeterministicShortcutPlan(speechUnderstandingResult.NormalizedTranscript, observation, out DesktopActionPlan shortcutPlan, out string shortcutResponse))
        {
            return new IntentGateDecision
            {
                ShouldSkipAnthropic = true,
                LocalOnlyResponse = shortcutResponse,
                LocalActionPlan = shortcutPlan,
                GatingSummary = "deterministic shortcut plan",
                TokenSavingSummary = "anthropic skipped for a deterministic local shortcut command.",
                ContextWindowMode = isContinuousConversationRunning ? "continuous_local_shortcut" : "local_shortcut"
            };
        }

        if (!speechUnderstandingResult.LooksActionable && isContinuousConversationRunning)
        {
            return new IntentGateDecision
            {
                ShouldSkipAnthropic = true,
                LocalOnlyResponse = "i'm here when you're ready.",
                GatingSummary = "non-actionable continuous follow-up",
                TokenSavingSummary = "anthropic skipped for non-actionable follow-up speech.",
                ContextWindowMode = "continuous_non_actionable"
            };
        }

        return new IntentGateDecision
        {
            ShouldSkipAnthropic = false,
            GatingSummary = "anthropic planning enabled",
            TokenSavingSummary = "anthropic planning enabled for this actionable turn.",
            ContextWindowMode = speechUnderstandingResult.ReusesTaskContext ? "task_follow_up" : "fresh_turn"
        };
    }

    private static IntentGateDecision BuildConnectorDecision(string skillName, ConnectorReadResult result)
    {
        string tokenSavingSummary = result.WasSuccessful
            ? "anthropic skipped for connector-backed read query."
            : result.IsConnectorConfigured
                ? "anthropic skipped because the read service handled the query with a connector-side failure."
                : "anthropic skipped because no connector-backed read path is configured yet.";

        return new IntentGateDecision
        {
            ShouldSkipAnthropic = true,
            LocalOnlyResponse = result.SpokenResponse,
            GatingSummary = result.Summary,
            TokenSavingSummary = tokenSavingSummary,
            ContextWindowMode = "connector_read",
            AppliedSkillName = skillName,
            ConnectorConfigured = result.IsConnectorConfigured
        };
    }

    private static bool ShouldIgnoreAmbientTurn(SpeechUnderstandingResult speechUnderstandingResult, DesktopObservation observation)
    {
        if (!speechUnderstandingResult.IsLikelyAmbientAudio)
        {
            return false;
        }

        return observation.ActiveMediaSessions.Any(mediaSession => mediaSession.IsPlaying)
            || speechUnderstandingResult.Confidence < 0.7;
    }

    private static bool TryBuildDeterministicShortcutPlan(
        string normalizedTranscript,
        DesktopObservation observation,
        out DesktopActionPlan desktopActionPlan,
        out string spokenResponse)
    {
        desktopActionPlan = DesktopActionPlan.Empty;
        spokenResponse = "";

        if (IsScrollDownCommand(normalizedTranscript))
        {
            desktopActionPlan = new DesktopActionPlan
            {
                Actions =
                [
                    new DesktopAction
                    {
                        ActionType = DesktopActionType.press_keys,
                        Keys = ["pagedown"],
                        SuccessCheck = "page scrolled down"
                    }
                ]
            };
            spokenResponse = "scrolling down.";
            return true;
        }

        if (IsScrollUpCommand(normalizedTranscript))
        {
            desktopActionPlan = new DesktopActionPlan
            {
                Actions =
                [
                    new DesktopAction
                    {
                        ActionType = DesktopActionType.press_keys,
                        Keys = ["pageup"],
                        SuccessCheck = "page scrolled up"
                    }
                ]
            };
            spokenResponse = "scrolling up.";
            return true;
        }

        if (observation.ActiveMediaSessions.Any(mediaSession => mediaSession.IsPlaying || !string.IsNullOrWhiteSpace(mediaSession.AppName)))
        {
            if (normalizedTranscript is "pause" or "pause music" or "pause the music" or "play" or "resume" or "resume music" or "play music")
            {
                desktopActionPlan = new DesktopActionPlan
                {
                    Actions =
                    [
                        new DesktopAction
                        {
                            ActionType = DesktopActionType.media_play_pause,
                            SuccessCheck = "media playback toggled"
                        }
                    ]
                };
                spokenResponse = "toggling playback.";
                return true;
            }

            if (normalizedTranscript is "next" or "next song" or "skip" or "skip song" or "play next")
            {
                desktopActionPlan = new DesktopActionPlan
                {
                    Actions =
                    [
                        new DesktopAction
                        {
                            ActionType = DesktopActionType.media_next,
                            SuccessCheck = "next media item started"
                        }
                    ]
                };
                spokenResponse = "skipping to the next track.";
                return true;
            }

            if (normalizedTranscript is "previous" or "previous song" or "go back" or "last song")
            {
                desktopActionPlan = new DesktopActionPlan
                {
                    Actions =
                    [
                        new DesktopAction
                        {
                            ActionType = DesktopActionType.media_previous,
                            SuccessCheck = "previous media item started"
                        }
                    ]
                };
                spokenResponse = "going to the previous track.";
                return true;
            }
        }

        return false;
    }

    private static bool IsScrollDownCommand(string normalizedTranscript)
    {
        return normalizedTranscript.Contains("scroll down", StringComparison.Ordinal)
            || normalizedTranscript == "scroll"
            || normalizedTranscript.Contains("page down", StringComparison.Ordinal);
    }

    private static bool IsScrollUpCommand(string normalizedTranscript)
    {
        return normalizedTranscript.Contains("scroll up", StringComparison.Ordinal)
            || normalizedTranscript.Contains("page up", StringComparison.Ordinal);
    }
}
