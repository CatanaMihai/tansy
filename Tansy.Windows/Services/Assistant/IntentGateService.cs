using System.Text.RegularExpressions;
using Tansy.Windows.Contracts;
using Tansy.Windows.Models.Assistant;
using Tansy.Windows.Models.Desktop;
using Tansy.Windows.Models.Memory;

namespace Tansy.Windows.Services.Assistant;

public sealed class IntentGateService : IIntentGateService
{
    private readonly IMusicPlaybackSkill musicPlaybackSkill;
    private readonly ICalendarReadService calendarReadService;
    private readonly IEmailReadService emailReadService;
    private readonly ILearningSkill learningSkill;
    private readonly IPageStudySkill pageStudySkill;
    private readonly bool usesSubscriptionPlanner;

    public IntentGateService(
        IMusicPlaybackSkill initializedMusicPlaybackSkill,
        ICalendarReadService initializedCalendarReadService,
        IEmailReadService initializedEmailReadService,
        ILearningSkill initializedLearningSkill,
        IPageStudySkill initializedPageStudySkill,
        bool initializedUsesSubscriptionPlanner)
    {
        musicPlaybackSkill = initializedMusicPlaybackSkill;
        calendarReadService = initializedCalendarReadService;
        emailReadService = initializedEmailReadService;
        learningSkill = initializedLearningSkill;
        pageStudySkill = initializedPageStudySkill;
        usesSubscriptionPlanner = initializedUsesSubscriptionPlanner;
    }

    public async Task<IntentGateDecision> EvaluateAsync(
        SpeechUnderstandingResult speechUnderstandingResult,
        DesktopObservation observation,
        TaskMemory taskMemory,
        LongTermMemory longTermMemory,
        bool isContinuousConversationRunning,
        CancellationToken cancellationToken)
    {
        if (!usesSubscriptionPlanner && isContinuousConversationRunning && ShouldIgnoreAmbientTurn(speechUnderstandingResult, observation))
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

        // The calendar and email connectors run in the Worker, which subscription modes do not use.
        if (!usesSubscriptionPlanner)
        {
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
        }

        // Reading a whole document scrolls the user's window, so it needs a clear request for one.
        // Everything else about the page is answered from what is on screen.
        ConnectorReadResult studyResult = usesSubscriptionPlanner && !AsksForWholeDocument(speechUnderstandingResult.NormalizedTranscript)
            ? new ConnectorReadResult { WasHandled = false }
            : await pageStudySkill.HandleAsync(
                speechUnderstandingResult.NormalizedTranscript,
                observation,
                cancellationToken);
        if (studyResult.WasHandled)
        {
            return BuildConnectorDecision("page_study_skill", studyResult);
        }

        ConnectorReadResult learningResult = usesSubscriptionPlanner && !IsLifeTrackerRequest(speechUnderstandingResult.NormalizedTranscript)
            ? new ConnectorReadResult { WasHandled = false }
            : await learningSkill.HandleAsync(speechUnderstandingResult.NormalizedTranscript, cancellationToken);
        if (learningResult.WasHandled)
        {
            return BuildConnectorDecision("learning_skill", learningResult);
        }

        // The music skill searches for the literal words, so "play something" looked for a song
        // called "something". A subscription planner understands the request instead.
        if (!usesSubscriptionPlanner && musicPlaybackSkill.TryBuildPlan(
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

        if (usesSubscriptionPlanner)
        {
            return TryBuildInstantCommand(speechUnderstandingResult.NormalizedTranscript, observation) ?? new IntentGateDecision
            {
                ShouldSkipAnthropic = false,
                GatingSummary = "answered by the subscription assistant",
                TokenSavingSummary = "subscription mode",
                ContextWindowMode = "conversation"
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

        return new IntentGateDecision
        {
            ShouldSkipAnthropic = false,
            GatingSummary = "anthropic planning enabled",
            TokenSavingSummary = "anthropic planning enabled for this actionable turn.",
            ContextWindowMode = speechUnderstandingResult.ReusesTaskContext ? "task_follow_up" : "fresh_turn"
        };
    }

    // "Explain this whole idea" is an ordinary question, so the document has to be named.
    private static bool AsksForWholeDocument(string normalizedTranscript) =>
        Regex.IsMatch(normalizedTranscript, @"\b(whole|entire|full)\s+(document|pdf|page|chapter|article|lecture|paper|thing)\b")
        && Regex.IsMatch(normalizedTranscript, @"\b(notes?|summar\w+|read)\b");

    // The learning skill matches words such as "notes on" and "start studying", which also appear
    // in ordinary study questions. Those belong to the assistant, which can see the screen.
    private static bool IsLifeTrackerRequest(string normalizedTranscript)
    {
        string[] assistantRequestHints = ["this", "page", "screen", "explain", "help", "quiz", "make ", "plan", "remember"];
        return !assistantRequestHints.Any(normalizedTranscript.Contains);
    }

    // Commands with only one possible meaning, handled without the wait for a reply. Words such as
    // "next" and "go back" are left out because they can be about the page or a quiz.
    private static IntentGateDecision? TryBuildInstantCommand(string normalizedTranscript, DesktopObservation observation)
    {
        // With a video and music both open, "the music" is the music app. Naming the session stops
        // Windows from choosing whichever one was used last.
        MediaSessionInfo? mediaSession = observation.ActiveMediaSessions
            .OrderByDescending(session => session.IsPlaying)
            .ThenByDescending(session => session.AppName.Contains("Music", StringComparison.OrdinalIgnoreCase)
                || session.AppName.Contains("Spotify", StringComparison.OrdinalIgnoreCase))
            .FirstOrDefault();
        bool hasMusic = mediaSession is not null;
        bool isMusicPlaying = mediaSession?.IsPlaying == true;
        DesktopActionTarget mediaTarget = new() { Kind = TargetKind.media_session, AppName = mediaSession?.AppName };
        // "Can you just play the next song please" is the same command as "next song".
        string commandText = Regex.Replace(normalizedTranscript.Trim(' ', '.', '!', '?').ToLowerInvariant(), @"^((just|please|okay|ok|now|and|can you|could you|play|skip to|go to)\s+)*(the\s+)?|\s+(please|now)$", "");
        (DesktopAction Action, string SpokenResponse)? command = commandText switch
        {
            "pause" or "pause music" or "pause the music" or "stop the music" or "stop" when isMusicPlaying =>
                (new DesktopAction { ActionType = DesktopActionType.media_play_pause, Target = mediaTarget }, "Paused."),
            "resume" or "resume music" or "resume the music" when hasMusic && !isMusicPlaying =>
                (new DesktopAction { ActionType = DesktopActionType.media_play_pause, Target = mediaTarget }, "Playing again."),
            "next song" or "next track" or "skip song" or "skip this song" or "skip" when isMusicPlaying =>
                (new DesktopAction { ActionType = DesktopActionType.media_next, Target = mediaTarget }, "Skipped."),
            "previous song" or "previous track" or "last song" when isMusicPlaying =>
                (new DesktopAction { ActionType = DesktopActionType.media_previous, Target = mediaTarget }, "Going back one."),
            "scroll down" or "page down" =>
                (new DesktopAction { ActionType = DesktopActionType.press_keys, Keys = ["pagedown"] }, "Okay."),
            "scroll up" or "page up" =>
                (new DesktopAction { ActionType = DesktopActionType.press_keys, Keys = ["pageup"] }, "Okay."),
            _ => null
        };

        return command is null
            ? null
            : new IntentGateDecision
            {
                ShouldSkipAnthropic = true,
                LocalOnlyResponse = command.Value.SpokenResponse,
                LocalActionPlan = new DesktopActionPlan { Actions = [command.Value.Action] },
                GatingSummary = "instant command",
                TokenSavingSummary = "handled instantly",
                ContextWindowMode = "instant_command"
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

        return observation.ActiveMediaSessions.Any(mediaSession => mediaSession.IsPlaying);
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
