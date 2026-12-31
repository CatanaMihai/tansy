using Clicky.Windows.Contracts;
using Clicky.Windows.Models;
using Clicky.Windows.Models.Assistant;
using Clicky.Windows.Models.Desktop;
using Clicky.Windows.Models.Memory;

namespace Clicky.Windows.Services.Assistant;

public sealed class ContextWindowPolicyService : IContextWindowPolicy
{
    private const int MaximumRecentTurns = 4;
    private const int MaximumConversationTurns = 10;

    // Long enough to read a chapter between two questions about it.
    private static readonly TimeSpan RecentConversationWindow = TimeSpan.FromMinutes(45);

    public ContextWindowSnapshot Build(
        SpeechUnderstandingResult speechUnderstandingResult,
        DesktopObservation observation,
        TaskMemory taskMemory,
        LongTermMemory longTermMemory,
        IReadOnlyList<TurnMemory> sessionTurns,
        IReadOnlyList<ConversationHistoryEntry> conversationHistory,
        bool isContinuousConversationRunning)
    {
        // Follow-ups and corrections rarely say "it" or "that", so recency decides what is relevant.
        TurnMemory[] recentTurns = sessionTurns
            .Where(turn => DateTimeOffset.Now - turn.Timestamp < RecentConversationWindow)
            .TakeLast(MaximumRecentTurns)
            .ToArray();
        bool reusedTaskContext = speechUnderstandingResult.ReusesTaskContext
            || isContinuousConversationRunning
            || recentTurns.Length > 0;
        string contextWindowMode = reusedTaskContext
            ? "task_follow_up"
            : isContinuousConversationRunning
                ? "fresh_turn_in_continuous_mode"
                : "fresh_turn";

        IReadOnlyList<TurnMemory> relevantTurns = reusedTaskContext
            ? recentTurns
            : [];

        IReadOnlyList<ConversationHistoryEntry> relevantConversationHistory = reusedTaskContext
            ? conversationHistory.TakeLast(MaximumConversationTurns).ToArray()
            : [];

        IReadOnlyList<CompanionScreenCapture> selectedScreenCaptures = SelectPlanningScreens(speechUnderstandingResult, observation);
        string screenSelectionMode = selectedScreenCaptures.Count == observation.ScreenCaptures.Count
            ? "full_desktop"
            : "focused_screen_subset";

        LongTermMemory trimmedLongTermMemory = BuildTrimmedLongTermMemory(longTermMemory, speechUnderstandingResult);
        string conversationSummary = BuildConversationSummary(taskMemory, relevantTurns, reusedTaskContext);
        string tokenSavingSummary = BuildTokenSavingSummary(reusedTaskContext, relevantTurns.Count, selectedScreenCaptures.Count, observation.ScreenCaptures.Count);

        return new ContextWindowSnapshot
        {
            ContextWindowMode = contextWindowMode,
            ReusedTaskContext = reusedTaskContext,
            TokenSavingModeEnabled = true,
            ConversationSummary = conversationSummary,
            TokenSavingSummary = tokenSavingSummary,
            ScreenSelectionMode = screenSelectionMode,
            ConversationHistory = relevantConversationHistory,
            RecentTurns = relevantTurns,
            LongTermMemory = trimmedLongTermMemory,
            SelectedScreenCaptures = selectedScreenCaptures
        };
    }

    private static IReadOnlyList<CompanionScreenCapture> SelectPlanningScreens(
        SpeechUnderstandingResult speechUnderstandingResult,
        DesktopObservation observation)
    {
        if (observation.ScreenCaptures.Count <= 2)
        {
            return observation.ScreenCaptures;
        }

        string normalizedTranscript = speechUnderstandingResult.NormalizedTranscript;
        bool explicitlyReferencesAnotherScreen =
            normalizedTranscript.Contains("other screen", StringComparison.Ordinal)
            || normalizedTranscript.Contains("second screen", StringComparison.Ordinal)
            || normalizedTranscript.Contains("screen 2", StringComparison.Ordinal)
            || normalizedTranscript.Contains("monitor 2", StringComparison.Ordinal);

        if (explicitlyReferencesAnotherScreen)
        {
            return observation.ScreenCaptures;
        }

        CompanionScreenCapture? cursorScreen = observation.ScreenCaptures.FirstOrDefault(screenCapture => screenCapture.IsCursorScreen);
        CompanionScreenCapture? foregroundScreen = ResolveForegroundScreen(observation);

        List<CompanionScreenCapture> selectedScreens = [];
        if (cursorScreen is not null)
        {
            selectedScreens.Add(cursorScreen);
        }

        if (foregroundScreen is not null && selectedScreens.All(selectedScreen => selectedScreen.ScreenId != foregroundScreen.ScreenId))
        {
            selectedScreens.Add(foregroundScreen);
        }

        if (selectedScreens.Count == 0)
        {
            selectedScreens.Add(observation.ScreenCaptures[0]);
        }

        return selectedScreens;
    }

    private static CompanionScreenCapture? ResolveForegroundScreen(DesktopObservation observation)
    {
        if (observation.ForegroundWindow is null)
        {
            return null;
        }

        int windowCenterX = observation.ForegroundWindow.Left + (observation.ForegroundWindow.Width / 2);
        int windowCenterY = observation.ForegroundWindow.Top + (observation.ForegroundWindow.Height / 2);

        return observation.ScreenCaptures.FirstOrDefault(screenCapture =>
            windowCenterX >= screenCapture.VirtualLeft
            && windowCenterX < screenCapture.VirtualLeft + screenCapture.PixelWidth
            && windowCenterY >= screenCapture.VirtualTop
            && windowCenterY < screenCapture.VirtualTop + screenCapture.PixelHeight);
    }

    private static LongTermMemory BuildTrimmedLongTermMemory(LongTermMemory longTermMemory, SpeechUnderstandingResult speechUnderstandingResult)
    {
        return new LongTermMemory
        {
            PreferredAppsByRole = new Dictionary<string, string>(longTermMemory.PreferredAppsByRole, StringComparer.OrdinalIgnoreCase),
            AppAliases = BuildRelevantAliases(longTermMemory.AppAliases, speechUnderstandingResult.NormalizedTranscript),
            PreferredBrowser = longTermMemory.PreferredBrowser,
            PreferredMusicApp = longTermMemory.PreferredMusicApp,
            PreferredMusicSource = longTermMemory.PreferredMusicSource,
            CalendarConnectorConfigured = longTermMemory.CalendarConnectorConfigured,
            EmailConnectorConfigured = longTermMemory.EmailConnectorConfigured,
            RememberedFacts = longTermMemory.RememberedFacts,
            RecentTargets = [],
            RecentSites = [],
            RecentTasks = []
        };
    }

    private static Dictionary<string, string> BuildRelevantAliases(Dictionary<string, string> appAliases, string normalizedTranscript)
    {
        Dictionary<string, string> relevantAliases = new(StringComparer.OrdinalIgnoreCase);
        foreach ((string alias, string mappedAppName) in appAliases)
        {
            if (normalizedTranscript.Contains(alias, StringComparison.OrdinalIgnoreCase))
            {
                relevantAliases[alias] = mappedAppName;
            }
        }

        return relevantAliases;
    }

    private static string BuildConversationSummary(
        TaskMemory taskMemory,
        IReadOnlyList<TurnMemory> relevantTurns,
        bool reusedTaskContext)
    {
        if (!reusedTaskContext)
        {
            return "fresh turn; ignore older tasks unless the user explicitly refers back to them.";
        }

        string currentTaskSummary = string.IsNullOrWhiteSpace(taskMemory.CurrentGoal)
            ? "continuing the current task"
            : $"continuing task: {taskMemory.CurrentGoal}";

        string recentTurnSummary = relevantTurns.Count == 0
            ? "no recent turn details kept"
            : string.Join(" | ", relevantTurns.Select(turn => $"{turn.NormalizedTranscript} => {turn.OutcomeSummary}"));

        return $"{currentTaskSummary}. relevant recent turns: {recentTurnSummary}.";
    }

    private static string BuildTokenSavingSummary(bool reusedTaskContext, int relevantTurnCount, int selectedScreenCount, int totalScreenCount)
    {
        string turnSummary = reusedTaskContext
            ? $"reused task context with {relevantTurnCount} recent turn(s)"
            : "fresh turn with no historical conversation replay";

        string screenSummary = selectedScreenCount == totalScreenCount
            ? $"using all {totalScreenCount} screen capture(s)"
            : $"reduced planning screens to {selectedScreenCount} of {totalScreenCount}";

        return $"{turnSummary}; {screenSummary}.";
    }
}
