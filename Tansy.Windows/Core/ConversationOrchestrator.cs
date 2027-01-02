using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Tansy.Windows.Configuration;
using Tansy.Windows.Contracts;
using Tansy.Windows.Infrastructure;
using Tansy.Windows.Models;
using Tansy.Windows.Models.Assistant;
using Tansy.Windows.Models.Board;
using Tansy.Windows.Models.Desktop;
using Tansy.Windows.Models.Memory;
using Tansy.Windows.Services.Overlay;
using Tansy.Windows.Services.Desktop;
using Tansy.Windows.Models.Progress;
using Tansy.Windows.Services.Progress;
using Tansy.Windows.Services.Board;
using NoteOverlay = Tansy.Windows.Services.Overlay.NoteOverlayService;

namespace Tansy.Windows.Core;

public sealed class ConversationOrchestrator
{
    private readonly IDesktopPlanningClient desktopPlanningClient;
    private readonly IChatClient chatClient;
    private readonly ITranscriptionProvider transcriptionProvider;
    private readonly ISpeechPlaybackClient speechPlaybackClient;
    private readonly IScreenCaptureService screenCaptureService;
    private readonly IGlobalPushToTalkService globalPushToTalkService;
    private readonly IOverlayPointerService overlayPointerService;
    private readonly IPermissionService permissionService;
    private readonly IDesktopStateService desktopStateService;
    private readonly IDesktopActionExecutor desktopActionExecutor;
    private readonly ISpeechUnderstandingService speechUnderstandingService;
    private readonly IMemoryStore memoryStore;
    private readonly IIntentGateService intentGateService;
    private readonly IContextWindowPolicy contextWindowPolicy;
    private readonly IReadingContextService readingContextService;
    private readonly bool usesSubscriptionPlanner;
    private readonly RuntimeCapabilityProfile runtimeCapabilityProfile;
    private readonly List<ConversationHistoryEntry> conversationHistory = [];
    private readonly SemaphoreSlim interactionLock = new(1, 1);
    private readonly SemaphoreSlim confirmationSemaphore = new(0, 1);
    private NoteOverlay? noteOverlayService;
    private readonly BoardService? board;
    private readonly AssistantProgress? progress;
    private BoardNarration? currentNarration;
    private bool isArrowWaiting;
    private readonly Channel<QueuedTask> taskQueue = Channel.CreateBounded<QueuedTask>(
        new BoundedChannelOptions(10) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
    private readonly List<string> queuedInputLabels = [];
    private CancellationTokenSource queueCts = new();

    // Time given to the companion cursor to visibly travel to a target before the
    // underlying action fires, so a targeted execution never looks instant.
    private const int CompanionTravelDelayMilliseconds = 550;

    private AssistantMemorySnapshot assistantMemorySnapshot;
    private CancellationTokenSource? activeInteractionCancellationTokenSource;
    private bool hasStarted;
    private bool isInteractionLockHeld;
    private bool confirmationApproved;
    private StreamingSpeech? currentStreamingSpeech;
    private string lastExecutionSummary = "";
    private readonly List<string> executionTrace = [];
    private Stopwatch? activeInteractionStopwatch;

    // Hands-free requests, which start with the wake word and need no keys.
    private static readonly TimeSpan PatienceAfterWakeWord = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PatienceAfterQuestion = TimeSpan.FromSeconds(7);
    private static readonly TimeSpan PatienceInConversation = TimeSpan.FromSeconds(25);
    private static readonly TimeSpan LongestRequest = TimeSpan.FromSeconds(40);
    private const int MaximumNoiseOnlyTurns = 2;

    // After a restart within this time, Tansy still knows what was being talked about.
    private static readonly TimeSpan LongestPauseInConversation = TimeSpan.FromHours(12);
    private readonly IWakeWordService? wakeWordService;
    private readonly AssistantInteractionOptions interactionOptions;
    private readonly SemaphoreSlim takingOverLock = new(1, 1);
    private Task handsFreeTask = Task.CompletedTask;
    private CancellationTokenSource? handsFreeCts;
    private TaskCompletionSource? turnCompletionSource;
    private bool isHandsFree;
    private bool isConversationMode;
    private bool isTakingOver;
    private bool wasInterrupted;
    private bool hasAskedToStop;
    private bool lastReplyWasQuestion;
    private int consecutiveNoiseOnlyTurnCount;

    // Whisper commonly produces these from background noise.
    private static readonly string[] NoiseOnlyTranscripts = ["", "you", "thank you", "thanks", "thanks for watching", "bye", "um", "uh", "hmm"];
    private readonly IMediaSessionService mediaSessionService;
    private readonly IOtherAppsVolume otherAppsVolume;

    public event EventHandler? StateChanged;
    public event EventHandler<ActivityLogEntry>? ActivityLogged;
    public event EventHandler? QueueChanged;
    // Raised with what the user meant and what Tansy answered.
    public event Action<string, string>? ExchangeCompleted;

    public bool IsRunning => hasStarted;
    public IReadOnlyList<string> RememberedFacts => assistantMemorySnapshot.LongTermMemory.RememberedFacts.ToList();

    public CompanionVoiceState VoiceState { get; private set; } = CompanionVoiceState.Idle;
    public string LastTranscript { get; private set; } = "Press Ctrl + Alt to talk to Tansy.";
    public string StreamingResponseText { get; private set; } = "";
    public string SelectedModel { get; private set; } = "claude-sonnet-4-6";
    public string ConfiguredWorkerBaseUrl { get; }
    public string WorkerConfigSourceDescription { get; }
    public DesktopConfirmationRequest? PendingConfirmation { get; private set; }
    public RuntimeCapabilityProfile RuntimeCapabilityProfile => runtimeCapabilityProfile;
    public double LatestTranscriptConfidence { get; private set; }
    public string AssistantConfidenceSummary { get; private set; } = "No transcript captured yet.";
    public string TargetResolutionSummary { get; private set; } = "No target resolved yet.";
    public PermissionSnapshot PermissionSnapshot { get; private set; } = new()
    {
        HasMicrophoneAccess = false,
        HasScreenCaptureAccess = false,
        HasGlobalShortcutAccess = false,
        MicrophoneStatusText = "Permission status has not been checked yet.",
        ScreenCaptureStatusText = "Permission status has not been checked yet.",
        GlobalShortcutStatusText = "Permission status has not been checked yet."
    };
    public string StatusHeadline { get; private set; } = "Windows scaffold is ready to be configured.";
    public string StatusDetail { get; private set; } = "Use the checks below, then start Tansy.";

    public string CurrentGoalSummary => assistantMemorySnapshot.CurrentTaskMemory.CurrentGoal;
    public string CurrentAppSummary => assistantMemorySnapshot.CurrentTaskMemory.ActiveAppName;
    public string CurrentDocumentSummary => assistantMemorySnapshot.CurrentTaskMemory.ActiveDocumentTitle;
    public string CurrentWebsiteSummary => assistantMemorySnapshot.CurrentTaskMemory.TargetWebsite;
    public string LastActionSummary => assistantMemorySnapshot.CurrentTaskMemory.LastActionSummary;
    public string CurrentTargetAppSummary { get; private set; } = "None";
    public string CurrentAppWorkflowSummary { get; private set; } = "None";
    public string CurrentUiTargetSummary { get; private set; } = "None";
    public string LatencyStatusSummary { get; private set; } = "No turn has completed yet.";
    public string CloudPlannerModeSummary { get; private set; } = "Planner idle.";
    public string LastVerificationSummary { get; private set; } = "No verification has run yet.";
    public string TokenSavingModeSummary { get; private set; } = "Token-saving mode is idle.";
    public string ContextWindowModeSummary { get; private set; } = "No planning context has been prepared yet.";
    public string ActiveTaskContextSummary =>
        $"goal: {DisplayOrNone(assistantMemorySnapshot.CurrentTaskMemory.CurrentGoal)}; " +
        $"app: {DisplayOrNone(assistantMemorySnapshot.CurrentTaskMemory.ActiveAppName)}; " +
        $"doc: {DisplayOrNone(assistantMemorySnapshot.CurrentTaskMemory.ActiveDocumentTitle)}; " +
        $"site: {DisplayOrNone(assistantMemorySnapshot.CurrentTaskMemory.TargetWebsite)}";
    public string ContextReuseSummary =>
        ContextWindowModeSummary.Contains("reused task context", StringComparison.OrdinalIgnoreCase)
            ? "Using follow-up context from the current task."
            : "Using a fresh task context for this turn.";
    public IReadOnlyList<string> ExecutionTrace => executionTrace;
    public IReadOnlyList<string> QueuedInputLabels => queuedInputLabels;
    public string LongTermMemorySummary =>
        $"browser: {DisplayOrNone(assistantMemorySnapshot.LongTermMemory.PreferredBrowser)}, music: {DisplayOrNone(assistantMemorySnapshot.LongTermMemory.PreferredMusicApp)}, source: {DisplayOrNone(assistantMemorySnapshot.LongTermMemory.PreferredMusicSource)}";

    public ConversationOrchestrator(
        IDesktopPlanningClient initializedDesktopPlanningClient,
        IChatClient initializedChatClient,
        ITranscriptionProvider initializedTranscriptionProvider,
        ISpeechPlaybackClient initializedSpeechPlaybackClient,
        IScreenCaptureService initializedScreenCaptureService,
        IGlobalPushToTalkService initializedGlobalPushToTalkService,
        IOverlayPointerService initializedOverlayPointerService,
        IPermissionService initializedPermissionService,
        IDesktopStateService initializedDesktopStateService,
        IDesktopActionExecutor initializedDesktopActionExecutor,
        IMediaSessionService initializedMediaSessionService,
        IOtherAppsVolume initializedOtherAppsVolume,
        ISpeechUnderstandingService initializedSpeechUnderstandingService,
        IMemoryStore initializedMemoryStore,
        IIntentGateService initializedIntentGateService,
        IContextWindowPolicy initializedContextWindowPolicy,
        IReadingContextService initializedReadingContextService,
        bool initializedUsesSubscriptionPlanner,
        RuntimeCapabilityProfile initializedRuntimeCapabilityProfile,
        IWakeWordService? initializedWakeWordService,
        AssistantInteractionOptions initializedInteractionOptions,
        string configuredWorkerBaseUrl,
        string workerConfigSourceDescription,
        NoteOverlay? initializedNoteOverlayService = null,
        BoardService? initializedBoard = null,
        AssistantProgress? initializedProgress = null)
    {
        progress = initializedProgress;
        board = initializedBoard;
        noteOverlayService = initializedNoteOverlayService;
        desktopPlanningClient = initializedDesktopPlanningClient;
        chatClient = initializedChatClient;
        transcriptionProvider = initializedTranscriptionProvider;
        speechPlaybackClient = initializedSpeechPlaybackClient;
        screenCaptureService = initializedScreenCaptureService;
        globalPushToTalkService = initializedGlobalPushToTalkService;
        overlayPointerService = initializedOverlayPointerService;
        permissionService = initializedPermissionService;
        desktopStateService = initializedDesktopStateService;
        desktopActionExecutor = initializedDesktopActionExecutor;
        mediaSessionService = initializedMediaSessionService;
        otherAppsVolume = initializedOtherAppsVolume;
        speechUnderstandingService = initializedSpeechUnderstandingService;
        memoryStore = initializedMemoryStore;
        intentGateService = initializedIntentGateService;
        contextWindowPolicy = initializedContextWindowPolicy;
        readingContextService = initializedReadingContextService;
        runtimeCapabilityProfile = initializedRuntimeCapabilityProfile;
        usesSubscriptionPlanner = initializedUsesSubscriptionPlanner;
        wakeWordService = initializedWakeWordService;
        interactionOptions = initializedInteractionOptions;
        ConfiguredWorkerBaseUrl = configuredWorkerBaseUrl;
        WorkerConfigSourceDescription = workerConfigSourceDescription;

        assistantMemorySnapshot = memoryStore.Load();
        if (DateTimeOffset.Now - assistantMemorySnapshot.LastTalkedAt < LongestPauseInConversation)
        {
            conversationHistory.AddRange(assistantMemorySnapshot.RecentConversation);
        }

        transcriptionProvider.PartialTranscriptUpdated += HandlePartialTranscriptUpdated;
        globalPushToTalkService.PushToTalkPressed += HandlePushToTalkPressed;
        globalPushToTalkService.PushToTalkReleased += HandlePushToTalkReleased;

        if (wakeWordService is not null)
        {
            wakeWordService.WakeWordDetected += HandleWakeWordDetected;
        }

        _ = Task.Run(() => ProcessQueueAsync(queueCts.Token));
    }

    public async Task StartAsync()
    {
        if (hasStarted)
        {
            return;
        }

        await RefreshPermissionsAsync();

        if (!PermissionSnapshot.IsReady)
        {
            VoiceState = CompanionVoiceState.Error;
            LastTranscript = "Windows setup is incomplete. Review the readiness checklist below.";
            StatusHeadline = "Tansy is not ready yet.";
            StatusDetail = "At least one required Windows capability is not available yet.";
            NotifyStateChanged();
            return;
        }

        await globalPushToTalkService.StartAsync(CancellationToken.None);
        await overlayPointerService.ShowStandbyAsync(CancellationToken.None);
        hasStarted = true;

        bool wakeActive = false;
        if (interactionOptions.WakeWordEnabled && wakeWordService is { IsSupported: true })
        {
            await wakeWordService.StartAsync(CancellationToken.None);
            wakeActive = wakeWordService.IsSupported;
        }

        StatusHeadline = "Tansy is listening in the background.";
        StatusDetail = wakeActive
            ? $"Say \"{interactionOptions.WakeWord}\" or hold Ctrl + Alt to talk."
            : "Hold Ctrl + Alt anywhere on Windows to talk.";
        NotifyStateChanged();
    }

    public async Task StopAsync()
    {
        if (!hasStarted)
        {
            return;
        }

        handsFreeCts?.Cancel();
        activeInteractionCancellationTokenSource?.Cancel();
        otherAppsVolume.Restore();

        // Drain and reset the task queue.
        queueCts.Cancel();
        queuedInputLabels.Clear();
        QueueChanged?.Invoke(this, EventArgs.Empty);
        queueCts = new CancellationTokenSource();
        _ = Task.Run(() => ProcessQueueAsync(queueCts.Token));

        if (wakeWordService is not null)
        {
            await wakeWordService.StopAsync(CancellationToken.None);
        }

        await globalPushToTalkService.StopAsync(CancellationToken.None);
        await speechPlaybackClient.StopAsync(CancellationToken.None);
        await overlayPointerService.HideAsync(CancellationToken.None);

        hasStarted = false;
        VoiceState = CompanionVoiceState.Idle;
        StatusHeadline = "Tansy is paused.";
        StatusDetail = "You can start it again from the tray or this window.";
        NotifyStateChanged();
    }

    public async Task RefreshPermissionsAsync()
    {
        PermissionSnapshot = await permissionService.GetPermissionSnapshotAsync(CancellationToken.None);

        if (PermissionSnapshot.IsReady)
        {
            StatusHeadline = hasStarted
                ? "Tansy is listening in the background."
                : "Tansy is ready.";
            StatusDetail = hasStarted
                ? "Hold Ctrl + Alt anywhere on Windows to talk."
                : "Start Tansy when you are ready to test the Windows flow.";
        }
        else
        {
            StatusHeadline = "Windows setup still needs attention.";
            StatusDetail = "Use the checklist to unlock microphone, display, or shortcut access.";
        }

        NotifyStateChanged();
    }

    public Task OpenMicrophonePrivacySettingsAsync() => permissionService.OpenMicrophonePrivacySettingsAsync(CancellationToken.None);

    public Task OpenScreenCaptureGuidanceAsync() => permissionService.OpenScreenCaptureGuidanceAsync(CancellationToken.None);

    public void SetSelectedModel(string selectedModel)
    {
        SelectedModel = selectedModel;
        NotifyStateChanged();
    }

    public void ClearCurrentTaskMemory()
    {
        memoryStore.ClearCurrentTask();
        assistantMemorySnapshot = memoryStore.Load();
        StatusHeadline = "Current task memory cleared.";
        StatusDetail = "Tansy kept long-term preferences but forgot the active task.";
        NotifyStateChanged();
    }

    public void ClearSessionMemory()
    {
        // It would otherwise be saved again after the next turn.
        conversationHistory.Clear();
        progress?.UnfinishedTasks.Clear();
        memoryStore.ClearSession();
        assistantMemorySnapshot = memoryStore.Load();
        StatusHeadline = "Session memory cleared.";
        StatusDetail = "Tansy forgot the current task and recent turns.";
        NotifyStateChanged();
    }

    public void ClearLongTermMemory()
    {
        progress?.Reviews.Clear();
        progress?.Quizzes.Clear();
        progress?.Actions.Clear();
        memoryStore.ClearLongTermMemory();
        assistantMemorySnapshot = memoryStore.Load();
        StatusHeadline = "Long-term memory cleared.";
        StatusDetail = "Tansy forgot app preferences and recent cross-session targets.";
        NotifyStateChanged();
    }

    public void ConfirmPendingAction()
    {
        if (VoiceState != CompanionVoiceState.ConfirmationPending)
        {
            return;
        }

        confirmationApproved = true;
        if (confirmationSemaphore.CurrentCount == 0)
        {
            confirmationSemaphore.Release();
        }
    }

    public void DenyPendingAction()
    {
        if (VoiceState != CompanionVoiceState.ConfirmationPending)
        {
            return;
        }

        confirmationApproved = false;
        if (confirmationSemaphore.CurrentCount == 0)
        {
            confirmationSemaphore.Release();
        }
    }

    public async Task SubmitTypedInputAsync(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        // Only a bare "stop" cancels. Questions such as "what is a stop codon" must get through.
        if (text.Trim().TrimEnd('.', '!').ToLowerInvariant() is "cancel" or "stop" or "nevermind" or "never mind" or "forget it")
        {
            queueCts.Cancel();
            queuedInputLabels.Clear();
            activeInteractionCancellationTokenSource?.Cancel();
            QueueChanged?.Invoke(this, EventArgs.Empty);
            queueCts = new CancellationTokenSource();
            _ = Task.Run(() => ProcessQueueAsync(queueCts.Token));
            return;
        }

        await QueueTypedInputAsync(text);
    }

    // For a button that should not have to wait until Tansy has finished talking.
    public async Task InterruptAndAskAsync(string text)
    {
        await takingOverLock.WaitAsync();
        try
        {
            await TakeOverAsync();
        }
        finally
        {
            takingOverLock.Release();
        }
        await SubmitTypedInputAsync(text);
    }

    public bool CanMakeQuizzes => usesSubscriptionPlanner;

    // For buttons that need to know when the request is over. Returns what Tansy said.
    public async Task<string> AskAndWaitAsync(string text)
    {
        StreamingResponseText = "";
        QueuedTask task = await QueueTypedInputAsync(text);
        await task.Completion.Task;
        return VoiceState == CompanionVoiceState.Error ? "" : StreamingResponseText;
    }

    private async Task<QueuedTask> QueueTypedInputAsync(string text)
    {
        QueuedTask task = new() { Input = text, InputMode = "typed", Confidence = 1.0 };
        queuedInputLabels.Add(text);
        QueueChanged?.Invoke(this, EventArgs.Empty);
        await taskQueue.Writer.WriteAsync(task);
        return task;
    }

    private async Task ProcessQueueAsync(CancellationToken cancellationToken)
    {
        await foreach (QueuedTask task in taskQueue.Reader.ReadAllAsync(cancellationToken))
        {
            if (cancellationToken.IsCancellationRequested)
            {
                task.Completion.TrySetResult();
                break;
            }

            queuedInputLabels.Remove(task.Input);
            QueueChanged?.Invoke(this, EventArgs.Empty);

            try
            {
                await ExecuteTypedTurnAsync(task.Input, cancellationToken);
            }
            finally
            {
                task.Completion.TrySetResult();
            }
        }
    }

    private async Task ExecuteTypedTurnAsync(string text, CancellationToken _queueToken)
    {
        await interactionLock.WaitAsync(CancellationToken.None);
        isInteractionLockHeld = true;

        activeInteractionCancellationTokenSource?.Cancel();
        activeInteractionCancellationTokenSource = new CancellationTokenSource();
        activeInteractionStopwatch = Stopwatch.StartNew();
        executionTrace.Clear();
        executionTrace.Add($"typed input: {text}");
        CurrentTargetAppSummary = "None";
        CurrentAppWorkflowSummary = "None";
        CurrentUiTargetSummary = "None";
        LastVerificationSummary = "Verification pending.";
        StreamingResponseText = "";
        LastTranscript = text;

        CancellationToken cancellationToken = activeInteractionCancellationTokenSource.Token;

        try
        {
            VoiceState = CompanionVoiceState.Processing;
            StatusHeadline = "Processing typed input...";
            StatusDetail = "Capturing screens and planning actions.";
            NotifyStateChanged();
            await overlayPointerService.ShowProcessingAsync(cancellationToken);

            SpeechUnderstandingResult speechUnderstandingResult = new()
            {
                RawTranscript = text,
                NormalizedTranscript = text,
                InterpretedIntentSummary = $"typed: {text}",
                Confidence = 1.0,
                IsLowConfidence = false,
                LooksActionable = true,
                ReusesTaskContext = !string.IsNullOrWhiteSpace(assistantMemorySnapshot.CurrentTaskMemory.CurrentGoal),
                IsLikelyAmbientAudio = false,
                Alternatives = [],
                LikelyMentionedApps = []
            };

            Task<IReadOnlyList<CompanionScreenCapture>> screenCapturesTask = screenCaptureService.CaptureAllScreensAsync(cancellationToken);
            LatestTranscriptConfidence = 1.0;
            AssistantConfidenceSummary = $"{runtimeCapabilityProfile.RuntimeMode} {runtimeCapabilityProfile.QualitySummary}; typed input (confidence 1.00)";
            AppendExecutionTrace($"typed input locked: {text}");
            NotifyStateChanged();

            await AnswerRequestAsync(speechUnderstandingResult, screenCapturesTask, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            VoiceState = CompanionVoiceState.Idle;
            NotifyStateChanged();
        }
        catch (Exception exception)
        {
            TansyWindowsLogger.LogException("ConversationOrchestrator.ExecuteTypedTurnAsync", exception);
            VoiceState = CompanionVoiceState.Error;
            LastTranscript = exception.Message;
            StatusHeadline = "Tansy encountered an error with the typed input.";
            NotifyStateChanged();
            await ApologizeForFailureAsync(exception);
        }
        finally
        {
            // Every outcome must release the lock, or the next typed or spoken request waits forever.
            PendingConfirmation = null;
            activeInteractionCancellationTokenSource = null;
            ReleaseInteractionLockIfHeld();
        }
    }

    private async void HandlePushToTalkPressed(object? sender, EventArgs e)
    {
        if (!await takingOverLock.WaitAsync(0))
        {
            return;
        }

        try
        {
            await TakeOverAsync();
            if (!await interactionLock.WaitAsync(LongestWaitToTakeOver))
            {
                otherAppsVolume.Restore();
                return;
            }
        }
        finally
        {
            takingOverLock.Release();
        }

        isInteractionLockHeld = true;
        wakeWordService?.Pause();
        otherAppsVolume.Dim();

        try
        {
            activeInteractionCancellationTokenSource?.Cancel();
            activeInteractionCancellationTokenSource = new CancellationTokenSource();
            activeInteractionStopwatch = Stopwatch.StartNew();
            executionTrace.Clear();
            executionTrace.Add("started listening");
            CurrentTargetAppSummary = "None";
            CurrentAppWorkflowSummary = "None";
            CurrentUiTargetSummary = "None";
            CloudPlannerModeSummary = runtimeCapabilityProfile.RuntimeMode != "local"
                ? "fast planner queued"
                : "local planner queued";
            LatencyStatusSummary = "hotkey received; starting speech capture.";
            LastVerificationSummary = "Verification pending.";

            VoiceState = CompanionVoiceState.Processing;
            StreamingResponseText = "";
            LastTranscript = "Starting microphone...";
            StatusHeadline = "Starting microphone...";
            StatusDetail = "Getting ready to hear you.";
            NotifyStateChanged();

            await overlayPointerService.ShowProcessingAsync(activeInteractionCancellationTokenSource.Token);
            await transcriptionProvider.StartStreamingSessionAsync(activeInteractionCancellationTokenSource.Token);

            VoiceState = CompanionVoiceState.Processing;
            LastTranscript = "Listening...";
            StatusHeadline = "Starting microphone...";
            StatusDetail = "Keep holding Ctrl + Alt while you speak.";
            NotifyStateChanged();
            await overlayPointerService.ShowListeningAsync(activeInteractionCancellationTokenSource.Token);
        }
        catch (Exception exception)
        {
            TansyWindowsLogger.LogException("HandlePushToTalkPressed", exception);
            otherAppsVolume.Restore();
            wakeWordService?.Resume();
            VoiceState = CompanionVoiceState.Error;
            LastTranscript = exception.Message;
            StatusHeadline = "Tansy could not start listening.";
            StatusDetail = "Check microphone access and then refresh the readiness checklist.";
            NotifyStateChanged();
            ReleaseInteractionLockIfHeld();
        }
    }

    private async void HandlePushToTalkReleased(object? sender, EventArgs e)
    {
        if (activeInteractionCancellationTokenSource is null)
        {
            return;
        }

        CancellationToken cancellationToken = activeInteractionCancellationTokenSource.Token;
        bool shouldStartConversation = false;

        try
        {
            VoiceState = CompanionVoiceState.Processing;
            StatusHeadline = "Processing your request...";
            StatusDetail = "Finalizing transcript and capturing screens.";
            LatencyStatusSummary = "finalizing transcript and preparing desktop observation.";
            NotifyStateChanged();

            await overlayPointerService.ShowProcessingAsync(cancellationToken);

            // Taken while the words are still being worked out, and shows what the user was looking at.
            Task<IReadOnlyList<CompanionScreenCapture>> screenCapturesTask = Task.Run(() => screenCaptureService.CaptureAllScreensAsync(cancellationToken), cancellationToken);
            FinalTranscriptResult finalTranscriptResult = await transcriptionProvider.StopStreamingSessionAsync(cancellationToken);
            // From here on the wake word interrupts whatever Tansy is doing.
            wakeWordService?.Resume();
            LogTiming("heard the request");
            SpeechUnderstandingResult speechUnderstandingResult = speechUnderstandingService.UnderstandTranscript(
                finalTranscriptResult,
                assistantMemorySnapshot.CurrentTaskMemory,
                assistantMemorySnapshot.LongTermMemory);

            LatestTranscriptConfidence = speechUnderstandingResult.Confidence;
            AssistantConfidenceSummary =
                $"{runtimeCapabilityProfile.RuntimeMode} {runtimeCapabilityProfile.QualitySummary}; transcript confidence {speechUnderstandingResult.Confidence:0.00}";
            LastTranscript = speechUnderstandingResult.NormalizedTranscript;
            AppendExecutionTrace($"transcript locked: {speechUnderstandingResult.NormalizedTranscript}");
            NotifyStateChanged();

            if (await IsRequestToStopAsync(finalTranscriptResult.Text, cancellationToken))
            {
                hasAskedToStop = true;
                VoiceState = CompanionVoiceState.Idle;
                NotifyStateChanged();
                return;
            }

            // In hands-free mode, coughs and typing should not get a spoken reply.
            if (isHandsFree && NoiseOnlyTranscripts.Contains(speechUnderstandingResult.NormalizedTranscript))
            {
                consecutiveNoiseOnlyTurnCount += 1;
                return;
            }

            if (SpokenCommand.EntersConversation(finalTranscriptResult.Text, out bool hasTopic))
            {
                TansyWindowsLogger.Log("ConversationOrchestrator: conversation mode is on.");
                isConversationMode = true;
                shouldStartConversation = !isHandsFree;
                if (!hasTopic)
                {
                    await SpeakSafelyAsync("Sure, let's talk. Just say stop when you're done.", cancellationToken);
                    return;
                }
            }

            if (speechUnderstandingResult.IsLowConfidence)
            {
                await HandleLowConfidenceTranscriptAsync(speechUnderstandingResult, cancellationToken);
                return;
            }

            await AnswerRequestAsync(speechUnderstandingResult, screenCapturesTask, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            TansyWindowsLogger.Log("HandlePushToTalkReleased: operation cancelled.");
            VoiceState = CompanionVoiceState.Idle;
            StatusHeadline = "Tansy stopped the current interaction.";
            StatusDetail = "You can try again immediately.";
            NotifyStateChanged();
        }
        catch (Exception exception)
        {
            TansyWindowsLogger.LogException("HandlePushToTalkReleased", exception);
            VoiceState = CompanionVoiceState.Error;
            LastTranscript = exception.Message;
            StatusHeadline = "Tansy hit a Windows-side error.";
            StatusDetail = $"See log: {TansyWindowsLogger.LogFilePath}";
            NotifyStateChanged();
            await ApologizeForFailureAsync(exception);
        }
        finally
        {
            PendingConfirmation = null;
            await overlayPointerService.HideAsync(CancellationToken.None);
            activeInteractionCancellationTokenSource = null;
            ReleaseInteractionLockIfHeld();
            if (hasStarted)
            {
                wakeWordService?.Resume();
            }

            if (!isHandsFree && !isTakingOver)
            {
                if (shouldStartConversation && hasStarted && !cancellationToken.IsCancellationRequested)
                {
                    handsFreeTask = RunHandsFreeAsync(null, startsInConversationMode: true);
                }
                else
                {
                    otherAppsVolume.Restore();
                }
            }

            // Signal the hands-free loop, if there is one, that this turn is done.
            turnCompletionSource?.TrySetResult();
        }
    }

    // Everything after the words are known, shared by voice and typed requests.
    private async Task AnswerRequestAsync(
        SpeechUnderstandingResult speechUnderstandingResult,
        Task<IReadOnlyList<CompanionScreenCapture>> screenCapturesTask,
        CancellationToken cancellationToken)
    {
        BoardNarration? narration = board is null ? null : new BoardNarration(board.BeginDrawing(), overlayPointerService, cancellationToken);
        StreamingSpeech streamingSpeech = new(sentences => SpeakSentencesSafelyAsync(narration?.PaceAsync(sentences, cancellationToken) ?? sentences, cancellationToken));
        currentStreamingSpeech = streamingSpeech;
        currentNarration = narration;
        isArrowWaiting = false;
        void FollowVoice(int spokenLength) => narration?.FollowVoice(spokenLength);
        speechPlaybackClient.CharactersSpoken += FollowVoice;
        try
        {
            await AnswerRequestAsync(speechUnderstandingResult, screenCapturesTask, streamingSpeech, cancellationToken);
        }
        finally
        {
            speechPlaybackClient.CharactersSpoken -= FollowVoice;
            narration?.Complete();
            streamingSpeech.Abandon();
        }
    }

    private async Task AnswerRequestAsync(
        SpeechUnderstandingResult speechUnderstandingResult,
        Task<IReadOnlyList<CompanionScreenCapture>> screenCapturesTask,
        StreamingSpeech streamingSpeech,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<CompanionScreenCapture> screenCaptures = await screenCapturesTask;
        if (screenCaptures.Count == 0)
        {
            throw new InvalidOperationException("Tansy could not capture any displays on Windows.");
        }
        AppendExecutionTrace($"captured {screenCaptures.Count} display image(s)");

        DesktopObservation observation = await desktopStateService.CaptureObservationAsync(
            speechUnderstandingResult.LikelyMentionedApps,
            screenCaptures,
            assistantMemorySnapshot.CurrentTaskMemory,
            lastExecutionSummary,
            cancellationToken);
        AppendExecutionTrace("captured desktop and ui observation");
        TaskMemory planningTaskMemory = BuildPlanningTaskMemory(speechUnderstandingResult, observation);
        ContextWindowSnapshot contextWindowSnapshot = contextWindowPolicy.Build(
            speechUnderstandingResult,
            observation,
            planningTaskMemory,
            assistantMemorySnapshot.LongTermMemory,
            assistantMemorySnapshot.SessionTurns,
            conversationHistory,
            isHandsFree);
        TokenSavingModeSummary = contextWindowSnapshot.TokenSavingSummary;
        ContextWindowModeSummary = $"{contextWindowSnapshot.ContextWindowMode} ({(contextWindowSnapshot.ReusedTaskContext ? "reused task context" : "fresh task context")})";

        IntentGateDecision intentGateDecision = await intentGateService.EvaluateAsync(
            speechUnderstandingResult,
            observation,
            planningTaskMemory,
            assistantMemorySnapshot.LongTermMemory,
            isHandsFree,
            cancellationToken);
        TokenSavingModeSummary = intentGateDecision.TokenSavingSummary;
        ContextWindowModeSummary = $"{intentGateDecision.ContextWindowMode} ({(contextWindowSnapshot.ReusedTaskContext ? "reused task context" : "fresh task context")})";
        AppendExecutionTrace(intentGateDecision.GatingSummary);
        UpdateConnectorAvailability(intentGateDecision);

        if (intentGateDecision.ShouldSkipAnthropic && intentGateDecision.LocalActionPlan.Actions.Count == 0)
        {
            VoiceState = CompanionVoiceState.Responding;
            CloudPlannerModeSummary = "anthropic skipped";
            TargetResolutionSummary = intentGateDecision.GatingSummary;
            NotifyStateChanged();

            await FinishTurnAsync(
                speechUnderstandingResult,
                screenCaptures,
                intentGateDecision.LocalOnlyResponse ?? "i'm here when you need me.",
                true,
                DesktopActionPlan.Empty,
                intentGateDecision.GatingSummary,
                cancellationToken);
            return;
        }

        StatusHeadline = "Planning actions...";
        StatusDetail = "Tansy is deciding what to do.";
        CloudPlannerModeSummary = intentGateDecision.ShouldSkipAnthropic
            ? "local shortcut planner"
            : runtimeCapabilityProfile.RuntimeMode != "local"
                ? "fast planner"
                : "local planner";
        LatencyStatusSummary = $"planning after {activeInteractionStopwatch?.ElapsedMilliseconds ?? 0} ms.";
        NotifyStateChanged();

        AssistantPlanResponse planResponse;
        if (intentGateDecision.ShouldSkipAnthropic)
        {
            planResponse = new AssistantPlanResponse
            {
                SpokenResponse = intentGateDecision.LocalOnlyResponse ?? "working on that.",
                Plan = intentGateDecision.LocalActionPlan,
                NeedsConfirmation = false,
                InterpretedUserGoal = speechUnderstandingResult.InterpretedIntentSummary,
                ResolvedContextSummary = intentGateDecision.GatingSummary,
                TargetResolutionConfidence = Math.Max(0.8, speechUnderstandingResult.Confidence)
            };
        }
        else
        {
            LogTiming("looked at the desktop");
            ReadingContext? reading = usesSubscriptionPlanner
                ? await readingContextService.CaptureAsync(observation, cancellationToken)
                : null;
            LogTiming("read the window in use");
            DesktopObservation planningObservation = CreatePlanningObservation(observation, contextWindowSnapshot.SelectedScreenCaptures, reading);
            currentNarration?.UseScreens([.. screenCaptures, .. new[] { reading?.CloseUp }.OfType<CompanionScreenCapture>()]);
            planResponse = await desktopPlanningClient.PlanActionsAsync(
                new DesktopPlanningRequest
                {
                    TranscriptText = speechUnderstandingResult.NormalizedTranscript,
                    RawTranscriptText = speechUnderstandingResult.RawTranscript,
                    TranscriptConfidence = speechUnderstandingResult.Confidence,
                    InterpretedIntentSummary = speechUnderstandingResult.InterpretedIntentSummary,
                    ConversationSummary = contextWindowSnapshot.ConversationSummary,
                    ContextWindowMode = contextWindowSnapshot.ContextWindowMode,
                    ScreenSelectionMode = contextWindowSnapshot.ScreenSelectionMode,
                    TokenSavingModeEnabled = contextWindowSnapshot.TokenSavingModeEnabled,
                    ReusedTaskContext = contextWindowSnapshot.ReusedTaskContext,
                    Observation = planningObservation,
                    ConversationHistory = contextWindowSnapshot.ConversationHistory,
                    TaskMemory = planningTaskMemory,
                    LongTermMemory = contextWindowSnapshot.LongTermMemory,
                    RecentTurns = contextWindowSnapshot.RecentTurns,
                    RuntimeCapabilityProfile = runtimeCapabilityProfile,
                    Model = SelectedModel,
                    IsConversation = isConversationMode,
                    Board = await DescribeBoardAsync(),
                    ProgressSummary = DescribeProgress(),
                    PlannerMode = "fast_planner"
                },
                onNarrationUpdate: update => HandleNarration(update, streamingSpeech),
                cancellationToken);
        }

        // Holding the shortcut is deliberate, so only hands-free listening can overhear something.
        if (planResponse.ShouldIgnore && isHandsFree)
        {
            TansyWindowsLogger.Log("ConversationOrchestrator: ignored speech that was not meant for Tansy.");
            consecutiveNoiseOnlyTurnCount += 1;
            VoiceState = CompanionVoiceState.Idle;
            StatusHeadline = "That didn't sound like it was for me.";
            NotifyStateChanged();
            return;
        }

        consecutiveNoiseOnlyTurnCount = 0;
        UpdateRememberedFacts(planResponse);

        TargetResolutionSummary = BuildTargetResolutionSummary(planResponse);
        SetCurrentExecutionTarget(planResponse.Plan);
        AppendExecutionTrace($"planner produced {planResponse.Plan.Actions.Count} action(s)");
        NotifyStateChanged();

        if (ShouldRequireConfirmation(planResponse, speechUnderstandingResult))
        {
            bool approved = await RequestConfirmationAsync(planResponse, speechUnderstandingResult.Confidence, cancellationToken);
            if (!approved)
            {
                string deniedResponse = usesSubscriptionPlanner ? "Okay, I won't." : "okay, i won't do that.";
                LogActivity("action cancelled by user", false);
                await FinishTurnAsync(
                    speechUnderstandingResult,
                    screenCaptures,
                    deniedResponse,
                    false,
                    DesktopActionPlan.Empty,
                    "user cancelled the requested action.",
                    cancellationToken);
                return;
            }
        }

        if (planResponse.Plan.Actions.Count > 0)
        {
            VoiceState = CompanionVoiceState.Executing;
            StatusHeadline = "Executing...";
            StatusDetail = $"Running {planResponse.Plan.Actions.Count} action(s).";
            LatencyStatusSummary = $"executing after {activeInteractionStopwatch?.ElapsedMilliseconds ?? 0} ms.";
            NotifyStateChanged();
            PointInstruction? executionCursorPoint = ResolveExecutionCursorPoint(planResponse, planResponse.Plan);
            if (executionCursorPoint?.HasCoordinate == true)
            {
                await overlayPointerService.ShowExecutingAtAsync(executionCursorPoint, screenCaptures, cancellationToken);
                AppendExecutionTrace($"execution cursor moved to {executionCursorPoint.PixelX:0},{executionCursorPoint.PixelY:0}");
                // Let the companion cursor visibly travel to the target before
                // the underlying action fires, so execution never looks instant.
                await Task.Delay(CompanionTravelDelayMilliseconds, cancellationToken);
            }
            else
            {
                await overlayPointerService.ShowExecutingAsync(cancellationToken);
            }

            if (planResponse.NeedsAnotherLook || planResponse.Plan.Actions.Any(action => IsFindingSomething(action) || IsSlowOnTv(action)))
            {
                SayWhileWorking(planResponse, streamingSpeech);
            }

            DesktopExecutionResult executionResult = await desktopActionExecutor.ExecutePlanAsync(
                planResponse.Plan,
                observation,
                cancellationToken);
            AppendExecutionTraceRange(executionResult.CompletedActionSummaries);
            UpdateCurrentInteractionState(executionResult, planResponse.Plan);

            DesktopObservation refreshedObservation = await desktopStateService.CaptureObservationAsync(
                speechUnderstandingResult.LikelyMentionedApps,
                screenCaptures,
                planningTaskMemory,
                executionResult.SpokenOutcome,
                cancellationToken);

            (bool wasVerified, string verificationSummary) = VerifyExecution(planResponse.Plan, refreshedObservation, executionResult);

            // Apps can take a few seconds to show a window. Wait before calling it a failure,
            // which would open the app a second time.
            bool isWaitingForWindow = planResponse.Plan.Actions.Any(action =>
                action.ActionType is DesktopActionType.open_app or DesktopActionType.focus_window);
            for (int attempt = 0; attempt < 5 && isWaitingForWindow && executionResult.WasSuccessful && !wasVerified; attempt += 1)
            {
                await Task.Delay(700, cancellationToken);
                refreshedObservation = await desktopStateService.CaptureObservationAsync(
                    speechUnderstandingResult.LikelyMentionedApps,
                    screenCaptures,
                    planningTaskMemory,
                    executionResult.SpokenOutcome,
                    cancellationToken);
                (wasVerified, verificationSummary) = VerifyExecution(planResponse.Plan, refreshedObservation, executionResult);
            }
            executionResult = new DesktopExecutionResult
            {
                WasSuccessful = executionResult.WasSuccessful && wasVerified,
                SpokenOutcome = executionResult.SpokenOutcome,
                FailedActionType = executionResult.FailedActionType,
                FailureReason = executionResult.FailureReason,
                NeedsRepair = executionResult.NeedsRepair || !wasVerified,
                VerificationSummary = verificationSummary,
                CompletedActionSummaries = executionResult.CompletedActionSummaries,
                Findings = executionResult.Findings,
                CurrentTargetApp = executionResult.CurrentTargetApp,
                CurrentWorkflowName = executionResult.CurrentWorkflowName,
                CurrentUiTarget = executionResult.CurrentUiTarget
            };
            LastVerificationSummary = verificationSummary;

            bool wasRepaired = !executionResult.WasSuccessful && executionResult.NeedsRepair;
            if (usesSubscriptionPlanner && !intentGateDecision.ShouldSkipAnthropic && (planResponse.NeedsAnotherLook || wasRepaired || executionResult.Findings.Length > 0))
            {
                wasRepaired = true;
                (planResponse, executionResult) = await ContinueTaskAsync(
                    speechUnderstandingResult,
                    planResponse,
                    executionResult,
                    planningTaskMemory,
                    streamingSpeech,
                    cancellationToken);
                LastVerificationSummary = executionResult.VerificationSummary;
            }
            else if (wasRepaired)
            {
                executionResult = await TryRepairAsync(
                    speechUnderstandingResult,
                    planResponse,
                    verificationSummary,
                    planningTaskMemory,
                    cancellationToken);
                AppendExecutionTraceRange(executionResult.CompletedActionSummaries);
                UpdateCurrentInteractionState(executionResult, planResponse.Plan);
                LastVerificationSummary = executionResult.VerificationSummary;
            }

            // Prefer the executor's spoken outcome: it reflects what ACTUALLY
            // happened (which app/session was controlled, any fallback), so it
            // stays truthful even when the planner guessed differently. Executor
            // outcomes are written to sound natural. Fall back to the planner's
            // reply only when the executor produced none.
            // The subscription assistant writes its reply to be said once the actions have
            // worked, so only a failure needs the executor's own words.
            // After a repair, SpokenOutcome already holds the reply for the second attempt.
            bool useAssistantReply = usesSubscriptionPlanner
                && !wasRepaired
                && executionResult.WasSuccessful
                && !planResponse.Plan.Actions.Any(IsSlowOnTv)
                && !string.IsNullOrWhiteSpace(planResponse.SpokenResponse);
            string executionSpokenText = !useAssistantReply && !string.IsNullOrWhiteSpace(executionResult.SpokenOutcome)
                ? executionResult.SpokenOutcome
                : planResponse.SpokenResponse;

            await FinishTurnAsync(
                speechUnderstandingResult,
                screenCaptures,
                executionSpokenText,
                executionResult.WasSuccessful,
                planResponse.Plan,
                executionResult.VerificationSummary,
                cancellationToken,
                planResponse,
                pointInstruction: null,
                streamingSpeech);
            return;
        }

        string spokenResponse = string.IsNullOrWhiteSpace(planResponse.SpokenResponse)
            ? usesSubscriptionPlanner ? "Sorry, I didn't catch that." : "i'm not confident enough to act on that yet."
            : planResponse.SpokenResponse;

        PointInstruction pointInstruction = planResponse.PointInstruction is not null
            ? PointInstructionParser.Parse(planResponse.PointInstruction)
            : PointInstructionParser.Parse(spokenResponse);

        // A separate instruction never holds words to say, even when it could not be read.
        if (planResponse.PointInstruction is not null || string.IsNullOrWhiteSpace(pointInstruction.SpokenText))
        {
            pointInstruction = new PointInstruction
            {
                SpokenText = spokenResponse,
                ElementLabel = pointInstruction.ElementLabel,
                ScreenNumber = pointInstruction.ScreenNumber,
                PixelX = pointInstruction.PixelX,
                PixelY = pointInstruction.PixelY
            };
        }

        await FinishTurnAsync(
            speechUnderstandingResult,
            screenCaptures,
            pointInstruction.SpokenText,
            true,
            planResponse.Plan,
            planResponse.ResolvedContextSummary,
            cancellationToken,
            planResponse,
            pointInstruction,
            streamingSpeech);
    }

    // Says and draws an answer while the rest of it is still arriving.
    private void HandleNarration(ChatStreamUpdate update, StreamingSpeech streamingSpeech)
    {
        if (update.Board is not null)
        {
            currentNarration?.Draw(update.Board);
            return;
        }

        if (update.IsSearchingWeb)
        {
            streamingSpeech.SayWhileWaiting("Let me look that up.");
            return;
        }

        if (update.IsThinkingLonger)
        {
            const string thinkingWords = "Give me a moment, I'm working out a good way to show you.";
            if (!streamingSpeech.HasStarted)
            {
                currentNarration?.AddLeadIn(thinkingWords);
                streamingSpeech.SayWhileWaiting(thinkingWords);
            }
            return;
        }

        if (VoiceState != CompanionVoiceState.Responding)
        {
            LogTiming("first words of the answer");
        }

        VoiceState = CompanionVoiceState.Responding;
        StreamingResponseText = update.FullText;
        if (update.CanBeSpokenNow)
        {
            currentNarration?.UsePointers(update.Pointers);
            if (update.HasAllWords)
            {
                streamingSpeech.SayRest(update.FullText);
            }
            else
            {
                streamingSpeech.Update(update.FullText);
            }
        }

        NotifyStateChanged();
    }

    // Once is enough while clicking through something, but each piece of code comes with its own words.
    private void SayWhileWorking(AssistantPlanResponse planResponse, StreamingSpeech streamingSpeech)
    {
        bool writesCode = planResponse.Plan.Actions.Any(action => action.ActionType == DesktopActionType.write_code);
        if (!string.IsNullOrWhiteSpace(planResponse.SpokenResponse) && (writesCode || !streamingSpeech.HasStarted))
        {
            currentNarration?.AddLeadIn(planResponse.SpokenResponse.Trim());
            streamingSpeech.SayBeforeAnswer(planResponse.SpokenResponse);
        }
    }

    private async Task HandleLowConfidenceTranscriptAsync(
        SpeechUnderstandingResult speechUnderstandingResult,
        CancellationToken cancellationToken)
    {
        string clarificationPrompt = speechUnderstandingResult.Alternatives.Count > 0
            ? $"i'm not fully sure i heard that right. did you mean: {string.Join(" or ", speechUnderstandingResult.Alternatives)}?"
            : "Sorry, I didn't catch that.";

        VoiceState = CompanionVoiceState.Responding;
        TargetResolutionSummary = "low confidence transcript; no action executed.";
        await FinishTurnAsync(
            speechUnderstandingResult,
            [],
            clarificationPrompt,
            false,
            DesktopActionPlan.Empty,
            "transcript confidence was too low to execute safely.",
            cancellationToken);
    }

    private async Task<bool> RequestConfirmationAsync(
        AssistantPlanResponse planResponse,
        double transcriptConfidence,
        CancellationToken cancellationToken)
    {
        string actionSummary = string.Join(", ", planResponse.Plan.Actions.Select(action => action.ActionType.ToString()));
        string targetDescription = planResponse.Plan.Actions
            .Select(action => action.Target?.AppName ?? action.Target?.WindowTitle ?? "")
            .FirstOrDefault(target => !string.IsNullOrWhiteSpace(target)) ?? "the target";

        PendingConfirmation = new DesktopConfirmationRequest
        {
            ActionSummary = actionSummary,
            TargetDescription = targetDescription,
            Reason = planResponse.ConfirmationReason ?? "this action may have unintended effects.",
            Plan = planResponse.Plan,
            TranscriptConfidence = transcriptConfidence
        };

        confirmationApproved = false;

        while (confirmationSemaphore.CurrentCount > 0)
        {
            await confirmationSemaphore.WaitAsync(CancellationToken.None);
        }

        VoiceState = CompanionVoiceState.ConfirmationPending;
        StatusHeadline = "Confirmation required.";
        StatusDetail = $"{actionSummary} - {PendingConfirmation.Reason}";
        NotifyStateChanged();

        string confirmationPrompt = usesSubscriptionPlanner
            ? string.IsNullOrWhiteSpace(planResponse.ConfirmationReason) ? "Just to check, shall I go ahead with that?" : planResponse.ConfirmationReason
            : $"should i {actionSummary.Replace("_", " ")} on {targetDescription}? just say yes or no.";
        if (currentStreamingSpeech is not null)
        {
            await currentStreamingSpeech.PauseAsync();
            currentNarration?.ForgetLeadIn();
        }

        await SpeakSafelyAsync(confirmationPrompt, cancellationToken);

        // Automatically listen for a spoken "yes"/"no" — no key press needed. The UI
        // Confirm/Cancel buttons resolve the same semaphore, so either path works.
        using CancellationTokenSource voiceConfirmCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task voiceListenerTask = ListenForSpokenConfirmationAsync(voiceConfirmCts.Token);

        await confirmationSemaphore.WaitAsync(cancellationToken);

        voiceConfirmCts.Cancel();
        try
        {
            await voiceListenerTask;
        }
        catch
        {
            // listener cleanup is best-effort
        }

        return confirmationApproved;
    }

    // Listen (auto-endpointed) for a spoken yes/no while a confirmation is pending.
    // Retries a few times for unclear answers; stops as soon as the confirmation is
    // resolved by voice or by a UI button (token cancelled).
    private async Task ListenForSpokenConfirmationAsync(CancellationToken cancellationToken)
    {
        const int MaximumAttempts = 2;
        for (int attempt = 1; attempt <= MaximumAttempts && !cancellationToken.IsCancellationRequested; attempt++)
        {
            string answer = "";
            try
            {
                await overlayPointerService.ShowListeningAsync(cancellationToken);
                wakeWordService?.Pause();
                await transcriptionProvider.StartStreamingSessionAsync(cancellationToken);
                bool gotSpeech = await WaitForUtteranceEndAsync(PatienceAfterQuestion, cancellationToken);

                if (gotSpeech)
                {
                    FinalTranscriptResult result = await transcriptionProvider.StopStreamingSessionAsync(cancellationToken);
                    answer = result.Text.ToLowerInvariant().Trim();
                    LastTranscript = result.Text;
                    NotifyStateChanged();
                }
                else
                {
                    await transcriptionProvider.CancelStreamingSessionAsync(CancellationToken.None);
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception exception)
            {
                TansyWindowsLogger.LogException("ConversationOrchestrator.ListenForSpokenConfirmationAsync", exception);
                return;
            }
            finally
            {
                wakeWordService?.Resume();
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            bool saidNo = SoundsLikeNo(answer);
            bool saidYes = SoundsLikeYes(answer);

            if (saidYes || saidNo)
            {
                confirmationApproved = saidYes && !saidNo;
                if (confirmationSemaphore.CurrentCount == 0)
                {
                    confirmationSemaphore.Release();
                }
                return;
            }

            if (attempt < MaximumAttempts)
            {
                await SpeakSafelyAsync("Sorry, was that a yes or a no?", cancellationToken);
            }
        }

        // No answer means no. Waiting on would leave Tansy stuck.
        if (!cancellationToken.IsCancellationRequested && confirmationSemaphore.CurrentCount == 0)
        {
            TansyWindowsLogger.Log("ConversationOrchestrator: nobody answered the question, so nothing was done.");
            confirmationApproved = false;
            confirmationSemaphore.Release();
        }
    }

    // Whole words only, so that "yes, do it now" does not count as "no".
    private static bool SoundsLikeYes(string answer) =>
        Regex.IsMatch(answer, @"\b(yes|yeah|yep|yup|confirm|do it|go ahead|sure|please do|ok|okay)\b");

    private static bool SoundsLikeNo(string answer) =>
        Regex.IsMatch(answer, @"\b(no|nope|nah|don't|do not|cancel|stop|not)\b");

    private void UpdateRememberedFacts(AssistantPlanResponse planResponse)
    {
        progress?.Apply(planResponse.Progress);

        const int MaximumRememberedFacts = 100;
        LongTermMemory longTermMemory = assistantMemorySnapshot.LongTermMemory;
        longTermMemory.RememberedFacts = longTermMemory.RememberedFacts
            .Where(fact => !planResponse.FactsToForget.Contains(fact, StringComparer.OrdinalIgnoreCase))
            .Concat(planResponse.FactsToRemember.Where(fact => !string.IsNullOrWhiteSpace(fact)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .TakeLast(MaximumRememberedFacts)
            .ToList();
    }

    // Keeps looking at the screen and acting until the request is really done. One plan made from
    // the first screenshot cannot know what the next page looks like.
    private async Task<(AssistantPlanResponse PlanResponse, DesktopExecutionResult ExecutionResult)> ContinueTaskAsync(
        SpeechUnderstandingResult speechUnderstandingResult,
        AssistantPlanResponse planResponse,
        DesktopExecutionResult executionResult,
        TaskMemory planningTaskMemory,
        StreamingSpeech streamingSpeech,
        CancellationToken cancellationToken)
    {
        const int MaximumLooks = 7;
        // Pages and apps need a moment to show the result of a click.
        TimeSpan settlingTime = TimeSpan.FromMilliseconds(1300);
        List<string> stepsSoFar = [];
        // The same steps without what was found, which can be a whole document.
        List<string> attemptedSteps = [];
        string taskTitle = string.IsNullOrWhiteSpace(planResponse.InterpretedUserGoal)
            ? speechUnderstandingResult.RawTranscript
            : planResponse.InterpretedUserGoal;

        for (int look = 1; look <= MaximumLooks; look += 1)
        {
            string attemptedActions = string.Join(", then ", planResponse.Plan.Actions.Select(DescribeAction));
            attemptedSteps.Add(executionResult.WasSuccessful ? attemptedActions : $"{attemptedActions} (failed)");
            stepsSoFar.Add(executionResult.WasSuccessful
                ? $"{stepsSoFar.Count + 1}. {attemptedActions}"
                : $"{stepsSoFar.Count + 1}. {attemptedActions}. This failed: {executionResult.FailureReason ?? executionResult.VerificationSummary}");
            if (executionResult.Findings.Length > 0)
            {
                stepsSoFar[^1] += $"{Environment.NewLine}{executionResult.Findings}";
            }

            if (executionResult.WasSuccessful && planResponse.Plan.Actions.Any(action => action.ActionType == DesktopActionType.write_code))
            {
                // Without this, "what's next?" seems unanswered and the next step gets explained as well.
                stepsSoFar[^1] += $"{Environment.NewLine}That is the step they asked for. If it looks right on the screen, explain those new lines now and stop. Leave guide null, and do not describe the next step.";
            }

            bool isLastLook = look == MaximumLooks;
            bool hasOnlySearched = planResponse.Plan.Actions.All(IsFindingSomething);
            if (!hasOnlySearched)
            {
                // Stays on the list if this is interrupted, even by a restart.
                progress?.UnfinishedTasks.Save(new UnfinishedTask { Title = taskTitle, Done = string.Join("; ", attemptedSteps), Next = "Look at the screen and carry on from there." });
                await Task.Delay(settlingTime, cancellationToken);
            }

            IReadOnlyList<CompanionScreenCapture> screenCaptures = await screenCaptureService.CaptureAllScreensAsync(cancellationToken);
            DesktopObservation observation = await desktopStateService.CaptureObservationAsync(
                speechUnderstandingResult.LikelyMentionedApps,
                screenCaptures,
                planningTaskMemory,
                executionResult.SpokenOutcome,
                cancellationToken);
            ContextWindowSnapshot contextWindowSnapshot = contextWindowPolicy.Build(
                speechUnderstandingResult,
                observation,
                planningTaskMemory,
                assistantMemorySnapshot.LongTermMemory,
                assistantMemorySnapshot.SessionTurns,
                conversationHistory,
                isHandsFree);
            StatusHeadline = "Checking how that went...";
            NotifyStateChanged();

            ReadingContext reading = await readingContextService.CaptureAsync(observation, cancellationToken);
            currentNarration?.UseScreens([.. screenCaptures, .. new[] { reading.CloseUp }.OfType<CompanionScreenCapture>()]);
            AssistantPlanResponse nextPlanResponse = await desktopPlanningClient.PlanActionsAsync(
                new DesktopPlanningRequest
                {
                    TranscriptText = speechUnderstandingResult.NormalizedTranscript,
                    RawTranscriptText = speechUnderstandingResult.RawTranscript,
                    TranscriptConfidence = speechUnderstandingResult.Confidence,
                    InterpretedIntentSummary = planResponse.InterpretedUserGoal,
                    ConversationSummary = contextWindowSnapshot.ConversationSummary,
                    ContextWindowMode = contextWindowSnapshot.ContextWindowMode,
                    ScreenSelectionMode = contextWindowSnapshot.ScreenSelectionMode,
                    TokenSavingModeEnabled = contextWindowSnapshot.TokenSavingModeEnabled,
                    ReusedTaskContext = contextWindowSnapshot.ReusedTaskContext,
                    Observation = CreatePlanningObservation(
                        observation,
                        screenCaptures,
                        reading),
                    IsConversation = isConversationMode,
                    Board = await DescribeBoardAsync(),
                    ProgressSummary = DescribeProgress(),
                    StepsSoFar = string.Join(Environment.NewLine, stepsSoFar)
                        + (isLastLook ? Environment.NewLine + "There are no steps left. Use no actions, and say honestly how far you got." : ""),
                    ConversationHistory = contextWindowSnapshot.ConversationHistory,
                    TaskMemory = planningTaskMemory,
                    LongTermMemory = contextWindowSnapshot.LongTermMemory,
                    RecentTurns = contextWindowSnapshot.RecentTurns,
                    RuntimeCapabilityProfile = runtimeCapabilityProfile,
                    Model = SelectedModel,
                    PlannerMode = "fast_planner"
                },
                update => HandleNarration(update, streamingSpeech),
                cancellationToken);
            UpdateRememberedFacts(nextPlanResponse);
            planResponse = nextPlanResponse;
            AppendExecutionTrace($"look {look}: {nextPlanResponse.Plan.Actions.Count} more action(s)");

            if (isLastLook || planResponse.Plan.Actions.Count == 0)
            {
                if (!isLastLook)
                {
                    progress?.UnfinishedTasks.Finish(taskTitle);
                }
                return (planResponse, BuildContinuedResult(planResponse.SpokenResponse, true, "checked the screen after acting."));
            }

            if (ShouldRequireConfirmation(planResponse, speechUnderstandingResult)
                && !await RequestConfirmationAsync(planResponse, speechUnderstandingResult.Confidence, cancellationToken))
            {
                progress?.UnfinishedTasks.Finish(taskTitle);
                return (planResponse, BuildContinuedResult("Okay, I won't.", false, "user cancelled the next step."));
            }

            if (planResponse.NeedsAnotherLook || planResponse.Plan.Actions.Any(action => IsFindingSomething(action) || IsSlowOnTv(action)))
            {
                SayWhileWorking(planResponse, streamingSpeech);
            }

            SetCurrentExecutionTarget(planResponse.Plan);
            VoiceState = CompanionVoiceState.Executing;
            NotifyStateChanged();
            PointInstruction? cursorPoint = ResolveExecutionCursorPoint(planResponse, planResponse.Plan);
            if (cursorPoint?.HasCoordinate == true)
            {
                await overlayPointerService.ShowExecutingAtAsync(cursorPoint, screenCaptures, cancellationToken);
                await Task.Delay(CompanionTravelDelayMilliseconds, cancellationToken);
            }

            executionResult = await desktopActionExecutor.ExecutePlanAsync(planResponse.Plan, observation, cancellationToken);
            AppendExecutionTraceRange(executionResult.CompletedActionSummaries);
            UpdateCurrentInteractionState(executionResult, planResponse.Plan);

            if (executionResult.WasSuccessful && !planResponse.NeedsAnotherLook && executionResult.Findings.Length == 0)
            {
                await Task.Delay(settlingTime, cancellationToken);
                DesktopObservation finalObservation = await desktopStateService.CaptureObservationAsync(
                    speechUnderstandingResult.LikelyMentionedApps,
                    screenCaptures,
                    planningTaskMemory,
                    executionResult.SpokenOutcome,
                    cancellationToken);
                (bool wasVerified, string verificationSummary) = VerifyExecution(planResponse.Plan, finalObservation, executionResult);
                if (!wasVerified)
                {
                    executionResult = BuildContinuedResult(executionResult.SpokenOutcome, false, verificationSummary);
                    continue;
                }

                progress?.UnfinishedTasks.Finish(taskTitle);
                string outcome = planResponse.Plan.Actions.Any(IsSlowOnTv) ? executionResult.SpokenOutcome : planResponse.SpokenResponse;
                return (planResponse, BuildContinuedResult(outcome, true, executionResult.VerificationSummary));
            }
        }

        // The last look always returns above.
        throw new InvalidOperationException("The task ended without a final reply.");
    }

    private static bool IsFindingSomething(DesktopAction action) =>
        action.ActionType is DesktopActionType.search_my_things or DesktopActionType.read_file;

    // The reply is said while Tansy waits for the television, so what happened is said afterwards.
    private static bool IsSlowOnTv(DesktopAction action) => action.Tv?.TakesAWhile == true;

    private string DescribeProgress() => usesSubscriptionPlanner ? progress?.Describe() ?? "" : "";

    // For the Undo buttons in the activity list. Returns what went wrong, or null.
    public async Task<string?> UndoPastActionAsync(int historyId)
    {
        try
        {
            IReadOnlyList<CompanionScreenCapture> screenCaptures = await screenCaptureService.CaptureAllScreensAsync(CancellationToken.None);
            DesktopObservation observation = await desktopStateService.CaptureObservationAsync(
                [], screenCaptures, assistantMemorySnapshot.CurrentTaskMemory, lastExecutionSummary, CancellationToken.None);
            DesktopExecutionResult result = await desktopActionExecutor.ExecutePlanAsync(
                new DesktopActionPlan { Actions = [new DesktopAction { ActionType = DesktopActionType.undo_action, HistoryId = historyId }] },
                observation,
                CancellationToken.None);
            return result.WasSuccessful ? null : result.FailureReason ?? "That could not be undone.";
        }
        catch (Exception exception)
        {
            TansyWindowsLogger.LogException("ConversationOrchestrator.UndoPastActionAsync", exception);
            return "That could not be undone.";
        }
    }

    private Task<BoardContext?> DescribeBoardAsync() =>
        usesSubscriptionPlanner && board is not null ? board.DescribeAsync() : Task.FromResult<BoardContext?>(null);

    private static DesktopExecutionResult BuildContinuedResult(string spokenOutcome, bool wasSuccessful, string verificationSummary) => new()
    {
        WasSuccessful = wasSuccessful,
        SpokenOutcome = spokenOutcome,
        VerificationSummary = verificationSummary,
        CompletedActionSummaries = []
    };

    private static string DescribeAction(DesktopAction action)
    {
        string position = action.CoordinateX is null ? "" : $"at {action.CoordinateX:0},{action.CoordinateY:0}";
        string keys = string.Join("+", action.Keys ?? []);
        return Regex.Replace(
            $"{action.ActionType} {action.Target?.AppName} {action.Target?.ElementName} {position} {action.Query} {action.Text} {action.Url} {keys} {action.Light} {action.Tv} {action.HistoryId}",
            @"\s+",
            " ").Trim();
    }

    private async Task<DesktopExecutionResult> TryRepairAsync(
        SpeechUnderstandingResult speechUnderstandingResult,
        AssistantPlanResponse originalPlanResponse,
        string failureReason,
        TaskMemory planningTaskMemory,
        CancellationToken cancellationToken)
    {
        TansyWindowsLogger.Log($"ConversationOrchestrator: attempting plan repair after: {failureReason}");

        // The first attempt may have changed the screen, so the planner needs to see it as it is now.
        IReadOnlyList<CompanionScreenCapture> screenCaptures = await screenCaptureService.CaptureAllScreensAsync(cancellationToken);
        string attemptedActions = string.Join(", ", originalPlanResponse.Plan.Actions.Select(action =>
            $"{action.ActionType} {action.Target?.AppName} {action.Query ?? action.Text}".Trim()));

        DesktopObservation refreshedObservation = await desktopStateService.CaptureObservationAsync(
            speechUnderstandingResult.LikelyMentionedApps,
            screenCaptures,
            assistantMemorySnapshot.CurrentTaskMemory,
            lastExecutionSummary,
            cancellationToken);
        ContextWindowSnapshot contextWindowSnapshot = contextWindowPolicy.Build(
            speechUnderstandingResult,
            refreshedObservation,
            planningTaskMemory,
            assistantMemorySnapshot.LongTermMemory,
            assistantMemorySnapshot.SessionTurns,
            conversationHistory,
            isHandsFree);

        AssistantPlanResponse repairedPlanResponse = await desktopPlanningClient.PlanActionsAsync(
            new DesktopPlanningRequest
            {
                TranscriptText = speechUnderstandingResult.NormalizedTranscript,
                RawTranscriptText = speechUnderstandingResult.RawTranscript,
                TranscriptConfidence = speechUnderstandingResult.Confidence,
                InterpretedIntentSummary = $"a first attempt failed. tried: {attemptedActions}. problem: {failureReason}",
                ConversationSummary = contextWindowSnapshot.ConversationSummary,
                ContextWindowMode = "repair_" + contextWindowSnapshot.ContextWindowMode,
                ScreenSelectionMode = contextWindowSnapshot.ScreenSelectionMode,
                TokenSavingModeEnabled = contextWindowSnapshot.TokenSavingModeEnabled,
                ReusedTaskContext = contextWindowSnapshot.ReusedTaskContext,
                Observation = CreatePlanningObservation(
                    refreshedObservation,
                    contextWindowSnapshot.SelectedScreenCaptures,
                    usesSubscriptionPlanner ? await readingContextService.CaptureAsync(refreshedObservation, cancellationToken) : null),
                FailedAttemptSummary = $"You tried: {attemptedActions}. What went wrong: {failureReason}",
                ConversationHistory = contextWindowSnapshot.ConversationHistory,
                TaskMemory = planningTaskMemory,
                LongTermMemory = contextWindowSnapshot.LongTermMemory,
                RecentTurns = contextWindowSnapshot.RecentTurns,
                RuntimeCapabilityProfile = runtimeCapabilityProfile,
                Model = SelectedModel,
                PlannerMode = "deep_reasoner"
            },
            _ => { },
            cancellationToken);
        CloudPlannerModeSummary = runtimeCapabilityProfile.RuntimeMode != "local"
            ? "deep reasoner repair"
            : "local repair planner";
        AppendExecutionTrace("requested repair plan");
        SetCurrentExecutionTarget(repairedPlanResponse.Plan);

        if (repairedPlanResponse.Plan.Actions.Count == 0)
        {
            return new DesktopExecutionResult
            {
                WasSuccessful = false,
                SpokenOutcome = repairedPlanResponse.SpokenResponse,
                VerificationSummary = "repair planner could not produce a safer plan.",
                CompletedActionSummaries = []
            };
        }

        if (ShouldRequireConfirmation(repairedPlanResponse, speechUnderstandingResult)
            && !await RequestConfirmationAsync(repairedPlanResponse, speechUnderstandingResult.Confidence, cancellationToken))
        {
            return new DesktopExecutionResult
            {
                WasSuccessful = false,
                SpokenOutcome = "Okay, I won't.",
                VerificationSummary = "user cancelled the second attempt.",
                CompletedActionSummaries = []
            };
        }

        PointInstruction? executionCursorPoint = ResolveExecutionCursorPoint(repairedPlanResponse, repairedPlanResponse.Plan);
        if (executionCursorPoint?.HasCoordinate == true)
        {
            await overlayPointerService.ShowExecutingAtAsync(executionCursorPoint, screenCaptures, cancellationToken);
            AppendExecutionTrace($"repair cursor moved to {executionCursorPoint.PixelX:0},{executionCursorPoint.PixelY:0}");
            await Task.Delay(CompanionTravelDelayMilliseconds, cancellationToken);
        }

        DesktopExecutionResult repairedExecutionResult = await desktopActionExecutor.ExecutePlanAsync(
            repairedPlanResponse.Plan,
            refreshedObservation,
            cancellationToken);

        DesktopObservation verificationObservation = await desktopStateService.CaptureObservationAsync(
            speechUnderstandingResult.LikelyMentionedApps,
            screenCaptures,
            planningTaskMemory,
            repairedExecutionResult.SpokenOutcome,
            cancellationToken);

        (bool wasVerified, string verificationSummary) = VerifyExecution(repairedPlanResponse.Plan, verificationObservation, repairedExecutionResult);
        return new DesktopExecutionResult
        {
            WasSuccessful = repairedExecutionResult.WasSuccessful && wasVerified,
            SpokenOutcome = usesSubscriptionPlanner && repairedExecutionResult.WasSuccessful
                ? repairedPlanResponse.SpokenResponse
                : repairedExecutionResult.SpokenOutcome,
            FailedActionType = repairedExecutionResult.FailedActionType,
            FailureReason = repairedExecutionResult.FailureReason,
            NeedsRepair = false,
            VerificationSummary = verificationSummary,
            CompletedActionSummaries = repairedExecutionResult.CompletedActionSummaries,
            CurrentTargetApp = repairedExecutionResult.CurrentTargetApp,
            CurrentWorkflowName = repairedExecutionResult.CurrentWorkflowName,
            CurrentUiTarget = repairedExecutionResult.CurrentUiTarget
        };
    }

    private async Task FinishTurnAsync(
        SpeechUnderstandingResult speechUnderstandingResult,
        IReadOnlyList<CompanionScreenCapture> screenCaptures,
        string spokenResponse,
        bool wasSuccessful,
        DesktopActionPlan desktopActionPlan,
        string verificationSummary,
        CancellationToken cancellationToken,
        AssistantPlanResponse? planResponse = null,
        PointInstruction? pointInstruction = null,
        StreamingSpeech? streamingSpeech = null)
    {
        lastExecutionSummary = verificationSummary;
        lastReplyWasQuestion = spokenResponse.TrimEnd().EndsWith('?');
        StreamingResponseText = spokenResponse;
        StatusHeadline = wasSuccessful ? "Tansy is ready for the next question." : "Tansy needs a clearer next step.";
        StatusDetail = verificationSummary;
        LastVerificationSummary = verificationSummary;
        activeInteractionStopwatch?.Stop();
        if (activeInteractionStopwatch is not null)
        {
            LatencyStatusSummary = $"completed in {activeInteractionStopwatch.ElapsedMilliseconds} ms.";
        }
        AppendExecutionTrace($"verification: {verificationSummary}");
        NotifyStateChanged();

        // The words next to the cursor would cover what it is pointing at on the board.
        if (currentNarration?.HasPointers != true)
        {
            await overlayPointerService.ShowResponseTextAsync(spokenResponse, cancellationToken);
        }
        if (pointInstruction?.HasCoordinate == true)
        {
            await overlayPointerService.PointToAsync(pointInstruction, screenCaptures, cancellationToken);
        }

        if (planResponse is not null && wasSuccessful && !string.IsNullOrWhiteSpace(planResponse.NoteContent))
        {
            noteOverlayService?.ShowNote(planResponse.NoteTitle, planResponse.NoteContent);
        }

        // Most of it is usually there already, drawn while the reply was arriving.
        if (planResponse?.Board is not null && wasSuccessful)
        {
            currentNarration?.Draw(planResponse.Board);
        }
        currentNarration?.Complete();

        if (streamingSpeech?.HasStarted == true)
        {
            await streamingSpeech.FinishAsync(spokenResponse);
        }
        else
        {
            await SpeakSafelyAsync(spokenResponse, cancellationToken);
        }

        // Auto-show explanatory responses as a persistent floating note so they don't disappear.
        // The subscription assistant decides for itself when a note helps.
        bool isExplanation = !usesSubscriptionPlanner && desktopActionPlan.Actions.Count == 0 && spokenResponse.Length > 60
            && !string.Equals(spokenResponse, "done.", StringComparison.OrdinalIgnoreCase);
        if (isExplanation)
        {
            noteOverlayService?.ShowNote("Tansy", spokenResponse);
        }

        // Keeping the corrected request stops a misheard word from confusing later turns.
        string understoodRequest = usesSubscriptionPlanner ? planResponse?.InterpretedUserGoal ?? "" : "";
        AddToHistory(
            string.IsNullOrWhiteSpace(understoodRequest) ? speechUnderstandingResult.NormalizedTranscript : understoodRequest,
            spokenResponse);
        UpdateMemory(speechUnderstandingResult, spokenResponse, wasSuccessful, desktopActionPlan, screenCaptures, verificationSummary);
        LogActivity(spokenResponse, wasSuccessful);

        VoiceState = CompanionVoiceState.Idle;
        // During a guide the arrow stays where the next click belongs.
        isArrowWaiting = progress?.Guide.Current is not null && (currentNarration?.EndsOnScreen == true || pointInstruction?.HasCoordinate == true);
        if (isArrowWaiting)
        {
            await overlayPointerService.WaitAtTargetAsync(cancellationToken);
        }
        else if (hasStarted)
        {
            await overlayPointerService.ShowStandbyAsync(cancellationToken);
        }
        NotifyStateChanged();
    }

    private void UpdateMemory(
        SpeechUnderstandingResult speechUnderstandingResult,
        string spokenResponse,
        bool wasSuccessful,
        DesktopActionPlan desktopActionPlan,
        IReadOnlyList<CompanionScreenCapture> screenCaptures,
        string verificationSummary)
    {
        string previousTaskSummary = BuildTaskArchiveSummary(assistantMemorySnapshot.CurrentTaskMemory);
        TaskMemory taskMemory = BuildUpdatedTaskMemoryBase(speechUnderstandingResult);
        taskMemory.LastSpokenText = spokenResponse;
        taskMemory.LastActionSummary = desktopActionPlan.Actions.Count > 0
            ? string.Join(", ", desktopActionPlan.Actions.Select(action => action.ActionType.ToString()))
            : spokenResponse;
        taskMemory.CurrentGoal = speechUnderstandingResult.InterpretedIntentSummary;
        taskMemory.PendingNextStep = "";

        foreach (DesktopAction desktopAction in desktopActionPlan.Actions)
        {
            if (!string.IsNullOrWhiteSpace(desktopAction.Target?.AppName))
            {
                taskMemory.ActiveAppName = desktopAction.Target.AppName!;
                taskMemory.LastSuccessfulTarget = desktopAction.Target.AppName!;
            }

            if (!string.IsNullOrWhiteSpace(desktopAction.Target?.WindowTitle))
            {
                taskMemory.ActiveWindowTitle = desktopAction.Target.WindowTitle!;
            }

            if ((desktopAction.ActionType is DesktopActionType.type_text or DesktopActionType.set_focused_text or DesktopActionType.open_new_document)
                && !string.IsNullOrWhiteSpace(desktopAction.Target?.WindowTitle))
            {
                taskMemory.ActiveDocumentTitle = desktopAction.Target.WindowTitle!;
            }

            if (desktopAction.ActionType == DesktopActionType.open_url && !string.IsNullOrWhiteSpace(desktopAction.Url))
            {
                taskMemory.TargetWebsite = desktopAction.Url!;
            }

            if (desktopAction.ActionType is DesktopActionType.browser_open_youtube_video or DesktopActionType.play_media_query)
            {
                taskMemory.TargetMediaItem = desktopAction.Query ?? desktopAction.Text ?? "";
            }
        }

        if (!wasSuccessful)
        {
            taskMemory.LastFailedTarget = taskMemory.ActiveAppName;
        }

        UpdateLongTermMemory(desktopActionPlan);

        List<TurnMemory> updatedTurns = assistantMemorySnapshot.SessionTurns.ToList();
        updatedTurns.Add(new TurnMemory
        {
            Timestamp = DateTimeOffset.Now,
            RawTranscript = speechUnderstandingResult.RawTranscript,
            NormalizedTranscript = speechUnderstandingResult.NormalizedTranscript,
            InterpretedIntentSummary = speechUnderstandingResult.InterpretedIntentSummary,
            TranscriptConfidence = speechUnderstandingResult.Confidence,
            ScreenLabels = screenCaptures.Select(screenCapture => screenCapture.Label).ToArray(),
            PlannedActions = desktopActionPlan.Actions.Select(action => action.ActionType.ToString()).ToArray(),
            OutcomeSummary = verificationSummary,
            WasSuccessful = wasSuccessful
        });

        updatedTurns = updatedTurns.TakeLast(25).ToList();

        assistantMemorySnapshot = new AssistantMemorySnapshot
        {
            CurrentTaskMemory = taskMemory,
            LongTermMemory = assistantMemorySnapshot.LongTermMemory,
            SessionTurns = updatedTurns,
            RecentConversation = conversationHistory.ToList(),
            LastTalkedAt = DateTimeOffset.Now,
            ArchivedTaskSummaries = UpdateArchivedTaskSummaries(
                assistantMemorySnapshot.ArchivedTaskSummaries,
                previousTaskSummary,
                taskMemory)
        };

        memoryStore.Save(assistantMemorySnapshot);
    }

    private void UpdateLongTermMemory(DesktopActionPlan desktopActionPlan)
    {
        LongTermMemory longTermMemory = assistantMemorySnapshot.LongTermMemory;

        foreach (DesktopAction desktopAction in desktopActionPlan.Actions)
        {
            string? appName = desktopAction.Target?.AppName;
            if (string.IsNullOrWhiteSpace(appName))
            {
                continue;
            }

            if (desktopAction.ActionType is DesktopActionType.open_app or DesktopActionType.focus_window)
            {
                longTermMemory.RecentTargets.Add(appName);
                if (appName.Contains("brave", StringComparison.OrdinalIgnoreCase)
                    || appName.Contains("chrome", StringComparison.OrdinalIgnoreCase)
                    || appName.Contains("edge", StringComparison.OrdinalIgnoreCase)
                    || appName.Contains("firefox", StringComparison.OrdinalIgnoreCase))
                {
                    longTermMemory.PreferredBrowser = appName;
                }

                if (appName.Contains("music", StringComparison.OrdinalIgnoreCase) || appName.Contains("spotify", StringComparison.OrdinalIgnoreCase))
                {
                    longTermMemory.PreferredMusicApp = appName;
                }
            }

            if (desktopAction.ActionType == DesktopActionType.browser_open_youtube_video)
            {
                longTermMemory.PreferredMusicSource = "youtube";
            }

            if (desktopAction.ActionType == DesktopActionType.play_media_query
                && appName.Contains("apple", StringComparison.OrdinalIgnoreCase))
            {
                longTermMemory.PreferredMusicSource = "apple music";
            }
        }

        if (!string.IsNullOrWhiteSpace(assistantMemorySnapshot.CurrentTaskMemory.TargetWebsite))
        {
            longTermMemory.RecentSites.Add(assistantMemorySnapshot.CurrentTaskMemory.TargetWebsite);
        }

        longTermMemory.RecentTargets = longTermMemory.RecentTargets
            .Where(target => !string.IsNullOrWhiteSpace(target))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .TakeLast(10)
            .ToList();
        longTermMemory.RecentSites = longTermMemory.RecentSites
            .Where(site => !string.IsNullOrWhiteSpace(site))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .TakeLast(10)
            .ToList();
        longTermMemory.RecentTasks = longTermMemory.RecentTasks
            .Append(assistantMemorySnapshot.CurrentTaskMemory.CurrentGoal)
            .Where(task => !string.IsNullOrWhiteSpace(task))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .TakeLast(10)
            .ToList();
    }

    private void UpdateConnectorAvailability(IntentGateDecision intentGateDecision)
    {
        if (!intentGateDecision.ConnectorConfigured.HasValue)
        {
            return;
        }

        if (intentGateDecision.AppliedSkillName == "calendar_read_skill")
        {
            assistantMemorySnapshot.LongTermMemory.CalendarConnectorConfigured = intentGateDecision.ConnectorConfigured.Value;
        }

        if (intentGateDecision.AppliedSkillName == "email_read_skill")
        {
            assistantMemorySnapshot.LongTermMemory.EmailConnectorConfigured = intentGateDecision.ConnectorConfigured.Value;
        }
    }

    private static (bool WasVerified, string VerificationSummary) VerifyExecution(
        DesktopActionPlan desktopActionPlan,
        DesktopObservation refreshedObservation,
        DesktopExecutionResult executionResult)
    {
        if (!executionResult.WasSuccessful)
        {
            return (false, string.IsNullOrWhiteSpace(executionResult.FailureReason)
                ? executionResult.VerificationSummary
                : executionResult.FailureReason!);
        }

        List<string> verificationNotes = [];

        foreach (DesktopAction desktopAction in desktopActionPlan.Actions)
        {
            switch (desktopAction.ActionType)
            {
                case DesktopActionType.open_app:
                case DesktopActionType.focus_window:
                    if (!string.IsNullOrWhiteSpace(desktopAction.Target?.AppName)
                        && WindowFinder.FindAll(desktopAction.Target.AppName, refreshedObservation.OpenWindows).Count > 0)
                    {
                        verificationNotes.Add($"{desktopAction.Target.AppName} is visible on the desktop.");
                    }
                    else if (!string.IsNullOrWhiteSpace(desktopAction.Target?.AppName))
                    {
                        return (false, $"i could not verify that {desktopAction.Target.AppName} opened or focused correctly.");
                    }
                    break;
                case DesktopActionType.open_url:
                case DesktopActionType.browser_search:
                case DesktopActionType.browser_open_youtube_video:
                case DesktopActionType.switch_browser_tab:
                    if (refreshedObservation.ForegroundWindow is not null
                        && refreshedObservation.BrowserCandidates.Any(browser => refreshedObservation.ForegroundWindow.ProcessName.Contains(
                            Path.GetFileNameWithoutExtension(browser.ExecutablePath),
                            StringComparison.OrdinalIgnoreCase)))
                    {
                        verificationNotes.Add("a browser is in the foreground.");
                    }
                    else
                    {
                        return (false, "i could not verify that the browser navigation completed.");
                    }
                    break;
                case DesktopActionType.click_visible_target:
                    if (VerifyUiActionSuccess(desktopAction, refreshedObservation, out string browserClickVerificationNote))
                    {
                        verificationNotes.Add(browserClickVerificationNote);
                    }
                    else
                    {
                        return (false, browserClickVerificationNote);
                    }
                    break;
                case DesktopActionType.scroll_surface:
                    verificationNotes.Add("the visible surface received a scroll action.");
                    break;
                // A window can ask about unsaved work instead of closing.
                case DesktopActionType.close_window when desktopAction.Target?.WindowHandleHint is long closedHandle:
                    if (refreshedObservation.OpenWindows.FirstOrDefault(window => window.Handle == new IntPtr(closedHandle)) is { } stillOpenWindow)
                    {
                        return (false, $"'{stillOpenWindow.Title}' is still open. It may be asking something.");
                    }
                    verificationNotes.Add("the window is closed.");
                    break;
                case DesktopActionType.minimize_window when desktopAction.Target?.WindowHandleHint is long minimizedHandle:
                    if (refreshedObservation.OpenWindows.FirstOrDefault(window => window.Handle == new IntPtr(minimizedHandle)) is { IsMinimized: false } notMinimizedWindow)
                    {
                        return (false, $"'{notMinimizedWindow.Title}' is still on the screen.");
                    }
                    verificationNotes.Add("the window is minimized.");
                    break;
                case DesktopActionType.set_system_volume:
                    verificationNotes.Add($"system volume is now {refreshedObservation.SystemVolume.VolumePercent}%.");
                    break;
                case DesktopActionType.media_play_pause:
                case DesktopActionType.media_next:
                case DesktopActionType.media_previous:
                case DesktopActionType.play_media_query:
                    if (refreshedObservation.ActiveMediaSessions.Count > 0)
                    {
                        verificationNotes.Add("a media session is active after the action.");
                    }
                    else
                    {
                        return (false, "i could not verify an active media session after that action.");
                    }
                    break;
                case DesktopActionType.type_text:
                    verificationNotes.Add("text entry was sent, but windows cannot verify inserted text content directly.");
                    break;
                case DesktopActionType.open_new_document:
                case DesktopActionType.run_app_workflow:
                case DesktopActionType.click_ui_element:
                case DesktopActionType.select_app_command:
                case DesktopActionType.interact_with_app:
                case DesktopActionType.set_focused_text:
                    if (!VerifyUiActionSuccess(desktopAction, refreshedObservation, out string uiVerificationNote))
                    {
                        return (false, uiVerificationNote);
                    }

                    verificationNotes.Add(uiVerificationNote);
                    break;
                default:
                    verificationNotes.Add(desktopAction.SuccessCheck ?? $"{desktopAction.ActionType} executed.");
                    break;
            }
        }

        if (desktopActionPlan.SuccessChecks.Count > 0)
        {
            verificationNotes.AddRange(desktopActionPlan.SuccessChecks);
        }

        return (true, string.Join(" ", verificationNotes.Where(note => !string.IsNullOrWhiteSpace(note))));
    }

    private static bool VerifyUiActionSuccess(
        DesktopAction desktopAction,
        DesktopObservation refreshedObservation,
        out string verificationNote)
    {
        WindowUiSummary? relevantSummary = refreshedObservation.TargetWindowUiSummary ?? refreshedObservation.ActiveWindowUiSummary;
        string successCheck = desktopAction.SuccessCheck
            ?? desktopAction.WorkflowName
            ?? desktopAction.Target?.AppWorkflowName
            ?? "";
        string refreshedWindowTitle = refreshedObservation.ForegroundWindow?.Title
            ?? relevantSummary?.WindowTitle
            ?? "";
        string previousWindowTitle = refreshedObservation.TaskMemory?.ActiveWindowTitle ?? "";
        string targetLabel = desktopAction.Target?.ElementName
            ?? desktopAction.AppCommandName
            ?? "";

        if (successCheck.Contains("word_document_surface_present", StringComparison.OrdinalIgnoreCase)
            || desktopAction.ActionType == DesktopActionType.open_new_document)
        {
            if (relevantSummary?.HasEditableDocumentSurface == true)
            {
                verificationNote = "the target app now shows an editable document surface.";
                return true;
            }

            verificationNote = "i could not verify an editable document surface after the requested app interaction.";
            return false;
        }

        if (successCheck.Contains("browser_navigation_ready", StringComparison.OrdinalIgnoreCase))
        {
            if (relevantSummary?.HasAddressBar == true || relevantSummary?.HasNewTabControl == true)
            {
                verificationNote = "the browser shows a navigation-ready ui state.";
                return true;
            }

            verificationNote = "i could not verify a browser navigation-ready state after that action.";
            return false;
        }

        if (successCheck.Contains("editable_text_surface_present", StringComparison.OrdinalIgnoreCase))
        {
            if (relevantSummary?.HasEditableDocumentSurface == true)
            {
                verificationNote = "the target app still shows an editable text surface.";
                return true;
            }

            verificationNote = "i could not verify that the editable text surface remained available.";
            return false;
        }

        bool browserLikeSummary = IsBrowserLikeAppName(relevantSummary?.AppName)
            || IsBrowserLikeAppName(refreshedObservation.ForegroundWindow?.ProcessName);

        if (browserLikeSummary
            && desktopAction.ActionType is DesktopActionType.click_ui_element
                or DesktopActionType.click_visible_target
                or DesktopActionType.interact_with_app
                or DesktopActionType.select_app_command)
        {
            if (!string.IsNullOrWhiteSpace(targetLabel)
                && refreshedWindowTitle.Contains(targetLabel, StringComparison.OrdinalIgnoreCase))
            {
                verificationNote = $"the browser now appears focused on {targetLabel}.";
                return true;
            }

            if (!string.IsNullOrWhiteSpace(previousWindowTitle)
                && !string.Equals(previousWindowTitle, refreshedWindowTitle, StringComparison.OrdinalIgnoreCase))
            {
                verificationNote = $"the browser title changed from '{previousWindowTitle}' to '{refreshedWindowTitle}'.";
                return true;
            }

            // Many clicks change nothing in the title, such as a quiz answer. Treating that as a
            // failure made Tansy click again, which could undo the first click.
            verificationNote = "clicked, although the browser title did not change.";
            return true;
        }

        verificationNote = desktopAction.SuccessCheck
            ?? $"{desktopAction.ActionType} executed with a matching ui summary.";
        return true;
    }

    private static bool IsBrowserLikeAppName(string? appName)
    {
        if (string.IsNullOrWhiteSpace(appName))
        {
            return false;
        }

        string loweredAppName = appName.ToLowerInvariant();
        return loweredAppName.Contains("chrome", StringComparison.Ordinal)
            || loweredAppName.Contains("edge", StringComparison.Ordinal)
            || loweredAppName.Contains("brave", StringComparison.Ordinal)
            || loweredAppName.Contains("firefox", StringComparison.Ordinal)
            || loweredAppName.Contains("opera", StringComparison.Ordinal)
            || loweredAppName.Contains("vivaldi", StringComparison.Ordinal);
    }

    private bool ShouldRequireConfirmation(AssistantPlanResponse assistantPlanResponse, SpeechUnderstandingResult speechUnderstandingResult)
    {
        if (assistantPlanResponse.Plan.Actions.Count == 0)
        {
            return false;
        }

        if (usesSubscriptionPlanner)
        {
            // It asks before anything that sends, deletes, or buys. A click can do any of those,
            // so its judgement comes before the action type.
            return assistantPlanResponse.NeedsConfirmation
                || assistantPlanResponse.Plan.Actions.Any(action =>
                    action.ActionType == DesktopActionType.press_keys
                    && !IsSafeShortcutAction(action)
                    && !IsEditingShortcut(action));
        }

        // Safe auto-run policy (plan: "Safe auto-run"): if every action in the plan
        // is low-risk (focusing/opening windows, browsing, scrolling, clicking
        // visible content, media, volume), just do it — never ask, even if the
        // planner over-flagged it or the transcript confidence is a little low.
        bool allActionsSafe = assistantPlanResponse.Plan.Actions.All(IsSafeAutoRunAction);
        if (allActionsSafe)
        {
            return false;
        }

        if (assistantPlanResponse.NeedsConfirmation)
        {
            return true;
        }

        // Only let low confidence trigger a prompt when a risky action is involved.
        if (speechUnderstandingResult.Confidence < 0.6)
        {
            return true;
        }

        return assistantPlanResponse.Plan.Actions.Any(action =>
            action.ActionType == DesktopActionType.close_window
            || (action.ActionType == DesktopActionType.press_keys && !IsSafeShortcutAction(action)));
    }

    // Low-risk actions that never need confirmation. Anything that types text,
    // closes windows, or sends arbitrary keystrokes is intentionally excluded.
    private static bool IsSafeAutoRunAction(DesktopAction action)
    {
        return action.ActionType switch
        {
            DesktopActionType.open_app => true,
            DesktopActionType.focus_window => true,
            DesktopActionType.move_window_to_display => true,
            DesktopActionType.minimize_window => true,
            DesktopActionType.minimize_all_windows => true,
            DesktopActionType.restore_window => true,
            DesktopActionType.maximize_window => true,
            DesktopActionType.open_url => true,
            DesktopActionType.browser_search => true,
            DesktopActionType.browser_open_youtube_video => true,
            DesktopActionType.switch_browser_tab => true,
            DesktopActionType.click_visible_target => true,
            DesktopActionType.scroll_surface => true,
            DesktopActionType.set_system_volume => true,
            DesktopActionType.set_light => true,
            DesktopActionType.control_tv => true,
            DesktopActionType.media_play_pause => true,
            DesktopActionType.media_next => true,
            DesktopActionType.media_previous => true,
            DesktopActionType.play_media_query => true,
            DesktopActionType.click_ui_element => true,
            DesktopActionType.select_app_command => true,
            _ => false
        };
    }

    private string BuildTargetResolutionSummary(AssistantPlanResponse assistantPlanResponse)
    {
        string confidenceText = $"{assistantPlanResponse.TargetResolutionConfidence:0.00}";
        string contextSummary = string.IsNullOrWhiteSpace(assistantPlanResponse.ResolvedContextSummary)
            ? "no extra context used"
            : assistantPlanResponse.ResolvedContextSummary;
        return $"target confidence {confidenceText}; {contextSummary}";
    }

    private async Task SpeakSafelyAsync(string text, CancellationToken cancellationToken)
    {
        try
        {
            await speechPlaybackClient.SpeakTextAsync(text, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            TansyWindowsLogger.Log("ConversationOrchestrator.SpeakSafelyAsync: playback cancelled.");
        }
        catch (Exception exception)
        {
            TansyWindowsLogger.LogException("ConversationOrchestrator.SpeakSafelyAsync", exception);
            StatusHeadline = "Voice playback failed, but the response text is still available.";
            StatusDetail = exception.Message;
            NotifyStateChanged();
        }
    }

    private async Task SpeakSentencesSafelyAsync(IAsyncEnumerable<string> sentences, CancellationToken cancellationToken)
    {
        try
        {
            await speechPlaybackClient.SpeakSentencesAsync(sentences, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            TansyWindowsLogger.Log("ConversationOrchestrator.SpeakSentencesSafelyAsync: playback cancelled.");
        }
        catch (Exception exception)
        {
            TansyWindowsLogger.LogException("ConversationOrchestrator.SpeakSentencesSafelyAsync", exception);
            StatusHeadline = "Voice playback failed, but the response text is still available.";
            StatusDetail = exception.Message;
            NotifyStateChanged();
        }
    }

    // Without this a failed turn just went quiet, and it looked as if Tansy had not listened.
    private Task ApologizeForFailureAsync(Exception exception)
    {
        string apology = exception switch
        {
            TimeoutException => "Sorry, that took too long and I gave up. Could you try again?",
            _ when exception.Message.Contains("limit", StringComparison.OrdinalIgnoreCase)
                && exception.Message.Contains("could not answer", StringComparison.OrdinalIgnoreCase) =>
                "It looks like you've reached your usage limit, so I can't answer until it resets.",
            _ when exception.Message.Contains("login", StringComparison.OrdinalIgnoreCase)
                || exception.Message.Contains("not installed", StringComparison.OrdinalIgnoreCase) =>
                "I can't reach my brain at the moment. You may need to sign in to Claude or Codex again.",
            _ => "Sorry, something went wrong on my side. Could you try that again?"
        };
        return SpeakSafelyAsync(apology, CancellationToken.None);
    }

    private void AddToHistory(string userText, string assistantText)
    {
        conversationHistory.Add(new ConversationHistoryEntry
        {
            UserPlaceholder = userText,
            AssistantResponse = assistantText
        });

        while (conversationHistory.Count > 12)
        {
            conversationHistory.RemoveAt(0);
        }

        ExchangeCompleted?.Invoke(userText, assistantText);
    }

    private void LogActivity(string description, bool wasSuccessful)
    {
        ActivityLogEntry activityLogEntry = new()
        {
            Timestamp = DateTime.Now.ToString("HH:mm:ss"),
            Description = description,
            WasSuccessful = wasSuccessful
        };

        if (System.Windows.Application.Current?.Dispatcher?.CheckAccess() == true)
        {
            ActivityLogged?.Invoke(this, activityLogEntry);
        }
        else
        {
            System.Windows.Application.Current?.Dispatcher?.InvokeAsync(() =>
                ActivityLogged?.Invoke(this, activityLogEntry));
        }
    }

    private void HandlePartialTranscriptUpdated(object? sender, string partialTranscriptText)
    {
        LastTranscript = partialTranscriptText;
        StatusHeadline = "Listening...";
        StatusDetail = "Live transcription is updating while you speak.";
        NotifyStateChanged();
    }

    private void ReleaseInteractionLockIfHeld()
    {
        if (isInteractionLockHeld)
        {
            interactionLock.Release();
            isInteractionLockHeld = false;
        }
    }

    private void LogTiming(string step) =>
        TansyWindowsLogger.Log($"ConversationOrchestrator: {step} at {activeInteractionStopwatch?.ElapsedMilliseconds ?? 0} ms.");

    // Hands-free requests

    private static readonly TimeSpan LongestWaitToTakeOver = TimeSpan.FromSeconds(3);

    private async void HandleWakeWordDetected(object? sender, WakeCall wakeCall)
    {
        // Someone who calls twice in a row only needs one answer.
        if (!hasStarted || !await takingOverLock.WaitAsync(0))
        {
            return;
        }

        try
        {
            // Asking something in between does not end a conversation.
            bool wasInConversation = isConversationMode;
            otherAppsVolume.Dim();
            wasInterrupted = await TakeOverAsync();
            TansyWindowsLogger.Log($"ConversationOrchestrator: called with the wake word{(wasInterrupted ? ", so the current request was stopped" : "")}.");
            handsFreeTask = RunHandsFreeAsync(wakeCall, wasInConversation);
        }
        catch (Exception exception)
        {
            TansyWindowsLogger.LogException("ConversationOrchestrator.HandleWakeWordDetected", exception);
            otherAppsVolume.Restore();
        }
        finally
        {
            takingOverLock.Release();
        }
    }

    // Stops whatever Tansy is doing or saying. Returns whether there was anything to stop.
    private async Task<bool> TakeOverAsync()
    {
        if (interactionLock.CurrentCount > 0 && handsFreeTask.IsCompleted)
        {
            return false;
        }

        isTakingOver = true;
        try
        {
            handsFreeCts?.Cancel();
            activeInteractionCancellationTokenSource?.Cancel();
            await speechPlaybackClient.StopAsync(CancellationToken.None);
            await handsFreeTask.WaitAsync(LongestWaitToTakeOver);
        }
        catch (TimeoutException)
        {
            TansyWindowsLogger.Log("ConversationOrchestrator: the previous request is slow to stop.");
        }
        finally
        {
            isTakingOver = false;
        }

        return true;
    }

    // Answers one request and then waits for the wake word again, except in conversation mode.
    private async Task RunHandsFreeAsync(WakeCall? wakeCall, bool startsInConversationMode)
    {
        isHandsFree = true;
        isConversationMode = startsInConversationMode;
        hasAskedToStop = false;
        consecutiveNoiseOnlyTurnCount = 0;
        CancellationTokenSource cts = new();
        handsFreeCts = cts;
        otherAppsVolume.Dim();

        try
        {
            TimeSpan patience = wakeCall is null ? PatienceInConversation : PatienceAfterWakeWord;
            while (hasStarted && !cts.IsCancellationRequested)
            {
                lastReplyWasQuestion = false;
                bool gotRequest = await RunOneHandsFreeTurnAsync(wakeCall, patience, cts.Token);
                wakeCall = null;
                wasInterrupted = false;
                // When Tansy asks something, it waits for the answer.
                bool expectsMore = isConversationMode || lastReplyWasQuestion;
                if (!gotRequest || hasAskedToStop || !expectsMore || consecutiveNoiseOnlyTurnCount >= MaximumNoiseOnlyTurns)
                {
                    break;
                }

                patience = isConversationMode ? PatienceInConversation : PatienceAfterQuestion;
            }
        }
        catch (Exception exception)
        {
            TansyWindowsLogger.LogException("ConversationOrchestrator.RunHandsFreeAsync", exception);
        }
        finally
        {
            if (isConversationMode)
            {
                TansyWindowsLogger.Log("ConversationOrchestrator: conversation mode is off.");
            }

            isHandsFree = false;
            isConversationMode = false;
            if (!isTakingOver)
            {
                otherAppsVolume.Restore();
            }

            if (hasStarted)
            {
                StatusHeadline = "Tansy is listening in the background.";
                StatusDetail = $"Say \"{interactionOptions.WakeWord}\" or hold Ctrl + Alt to talk.";
                VoiceState = CompanionVoiceState.Idle;
                NotifyStateChanged();
                if (!isArrowWaiting)
                {
                    await overlayPointerService.ShowStandbyAsync(CancellationToken.None);
                }
            }
        }
    }

    // Listens until the user has finished speaking, then answers the same way as push-to-talk.
    // Returns false if nothing was said.
    private async Task<bool> RunOneHandsFreeTurnAsync(WakeCall? wakeCall, TimeSpan patience, CancellationToken handsFreeToken)
    {
        if (!await interactionLock.WaitAsync(LongestWaitToTakeOver, CancellationToken.None))
        {
            return false;
        }

        isInteractionLockHeld = true;
        CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(handsFreeToken);
        activeInteractionCancellationTokenSource = cts;

        try
        {
            wakeWordService?.Pause();
            activeInteractionStopwatch = Stopwatch.StartNew();
            executionTrace.Clear();
            executionTrace.Add(wakeCall is not null ? "called with the wake word" : "continuing conversation");
            StreamingResponseText = "";
            await (wakeCall is null
                ? transcriptionProvider.StartStreamingSessionAsync(cts.Token)
                : transcriptionProvider.StartStreamingSessionAsync(wakeCall, cts.Token));
            VoiceState = CompanionVoiceState.Listening;
            LastTranscript = "Listening...";
            StatusHeadline = isConversationMode ? "Conversation mode" : "Listening...";
            StatusDetail = isConversationMode ? "Just talk. Say \"stop\" when you're done." : "Go ahead.";
            NotifyStateChanged();
            await overlayPointerService.ShowListeningAsync(cts.Token);

            if (!await WaitForUtteranceEndAsync(patience, cts.Token) || cts.IsCancellationRequested)
            {
                await StopListeningWithoutRequestAsync();
                return false;
            }

            LogTiming("the user finished speaking");
            // Timings are most useful from the moment the user starts waiting.
            activeInteractionStopwatch = Stopwatch.StartNew();
            turnCompletionSource = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            HandlePushToTalkReleased(this, EventArgs.Empty);
            await turnCompletionSource.Task;
            turnCompletionSource = null;
            return true;
        }
        catch (Exception exception)
        {
            if (!cts.IsCancellationRequested)
            {
                TansyWindowsLogger.LogException("ConversationOrchestrator.RunOneHandsFreeTurnAsync", exception);
            }

            await StopListeningWithoutRequestAsync();
            return false;
        }
    }

    private async Task StopListeningWithoutRequestAsync()
    {
        try
        {
            await transcriptionProvider.CancelStreamingSessionAsync(CancellationToken.None);
        }
        catch (Exception exception)
        {
            TansyWindowsLogger.LogException("ConversationOrchestrator.StopListeningWithoutRequestAsync", exception);
        }

        activeInteractionCancellationTokenSource = null;
        ReleaseInteractionLockIfHeld();
        wakeWordService?.Resume();
    }

    // "Stop" on its own means the music, unless Tansy was talking or a conversation is going on.
    private async Task<bool> IsRequestToStopAsync(string transcript, CancellationToken cancellationToken)
    {
        if (!isHandsFree || !SpokenCommand.IsStop(transcript))
        {
            return false;
        }

        return wasInterrupted
            || isConversationMode
            || !SpokenCommand.IsPlainStop(transcript)
            || !(await mediaSessionService.GetActiveSessionsAsync(cancellationToken)).Any(session => session.IsPlaying);
    }

    // Returns true once the user has finished a request, and false when nothing was said in time.
    private async Task<bool> WaitForUtteranceEndAsync(TimeSpan patience, CancellationToken cancellationToken)
    {
        // For providers that only send live text.
        TimeSpan silenceWindow = TimeSpan.FromMilliseconds(1500);
        Stopwatch sinceStart = Stopwatch.StartNew();
        Stopwatch sinceLastWord = Stopwatch.StartNew();
        string lastSeen = "";
        bool gotSpeech = false;

        while (!cancellationToken.IsCancellationRequested)
        {
            string current = LastTranscript;
            if (current != lastSeen && !string.IsNullOrWhiteSpace(current) && !current.StartsWith("Listening", StringComparison.OrdinalIgnoreCase))
            {
                lastSeen = current;
                sinceLastWord.Restart();
                gotSpeech = true;
            }

            bool isQuiet = !gotSpeech || sinceLastWord.Elapsed >= silenceWindow;
            bool? isComplete = transcriptionProvider.IsRequestComplete;
            if (isComplete ?? (gotSpeech && isQuiet))
            {
                return true;
            }

            if (isQuiet && sinceStart.Elapsed >= patience)
            {
                return false;
            }

            if (sinceStart.Elapsed >= LongestRequest)
            {
                return gotSpeech;
            }

            try
            {
                await Task.Delay(50, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }

        return false;
    }

    private TaskMemory BuildPlanningTaskMemory(
        SpeechUnderstandingResult speechUnderstandingResult,
        DesktopObservation observation)
    {
        TaskMemory planningTaskMemory = CloneTaskMemory(assistantMemorySnapshot.CurrentTaskMemory);
        ResetStaleTaskContextIfNeeded(planningTaskMemory, speechUnderstandingResult.NormalizedTranscript);

        if (observation.ForegroundWindow is not null)
        {
            planningTaskMemory.ActiveAppName = observation.ForegroundWindow.ProcessName;
            planningTaskMemory.ActiveWindowTitle = observation.ForegroundWindow.Title;
        }

        if (speechUnderstandingResult.LikelyMentionedApps.Count > 0)
        {
            planningTaskMemory.LastSuccessfulTarget = speechUnderstandingResult.LikelyMentionedApps[0];
        }

        return planningTaskMemory;
    }

    private TaskMemory BuildUpdatedTaskMemoryBase(SpeechUnderstandingResult speechUnderstandingResult)
    {
        TaskMemory updatedTaskMemory = CloneTaskMemory(assistantMemorySnapshot.CurrentTaskMemory);
        ResetStaleTaskContextIfNeeded(updatedTaskMemory, speechUnderstandingResult.NormalizedTranscript);
        return updatedTaskMemory;
    }

    private static TaskMemory CloneTaskMemory(TaskMemory sourceTaskMemory)
    {
        return new TaskMemory
        {
            CurrentGoal = sourceTaskMemory.CurrentGoal,
            ActiveAppName = sourceTaskMemory.ActiveAppName,
            ActiveWindowTitle = sourceTaskMemory.ActiveWindowTitle,
            ActiveDocumentTitle = sourceTaskMemory.ActiveDocumentTitle,
            TargetWebsite = sourceTaskMemory.TargetWebsite,
            TargetMediaItem = sourceTaskMemory.TargetMediaItem,
            PendingNextStep = sourceTaskMemory.PendingNextStep,
            LastSuccessfulTarget = sourceTaskMemory.LastSuccessfulTarget,
            LastFailedTarget = sourceTaskMemory.LastFailedTarget,
            LastSpokenText = sourceTaskMemory.LastSpokenText,
            LastActionSummary = sourceTaskMemory.LastActionSummary
        };
    }

    private static void ResetStaleTaskContextIfNeeded(TaskMemory taskMemory, string normalizedTranscript)
    {
        if (ShouldCarryForwardTaskContext(normalizedTranscript))
        {
            if (ShouldPreferVisibleSurfaceContext(normalizedTranscript))
            {
                taskMemory.TargetWebsite = "";
                taskMemory.TargetMediaItem = "";
                taskMemory.PendingNextStep = "";
            }

            return;
        }

        taskMemory.ActiveDocumentTitle = "";
        taskMemory.TargetWebsite = "";
        taskMemory.TargetMediaItem = "";
        taskMemory.PendingNextStep = "";
        taskMemory.LastFailedTarget = "";
        taskMemory.CurrentGoal = "";
    }

    private static bool ShouldCarryForwardTaskContext(string normalizedTranscript)
    {
        string[] explicitFollowUpHints =
        [
            " it ", " that ", " there ", " this tab", " this page", " this window", " this document",
            "the other screen", "other monitor", "again", "continue", "same one", "same tab",
            "same page", "scroll there", "move it", "play it", "open it", "close it", "type that"
        ];

        string paddedTranscript = $" {normalizedTranscript.Trim().ToLowerInvariant()} ";
        return explicitFollowUpHints.Any(paddedTranscript.Contains);
    }

    private static bool ShouldPreferVisibleSurfaceContext(string normalizedTranscript)
    {
        string loweredTranscript = normalizedTranscript.ToLowerInvariant();
        return loweredTranscript.Contains("scroll", StringComparison.Ordinal)
            || loweredTranscript.Contains("page", StringComparison.Ordinal)
            || loweredTranscript.Contains("tab", StringComparison.Ordinal)
            || loweredTranscript.Contains("window", StringComparison.Ordinal)
            || loweredTranscript.Contains("click", StringComparison.Ordinal);
    }

    private static PointInstruction? ResolveExecutionCursorPoint(
        AssistantPlanResponse assistantPlanResponse,
        DesktopActionPlan desktopActionPlan)
    {
        if (!string.IsNullOrWhiteSpace(assistantPlanResponse.PointInstruction))
        {
            PointInstruction parsedPointInstruction = PointInstructionParser.Parse(assistantPlanResponse.PointInstruction);
            if (parsedPointInstruction.HasCoordinate)
            {
                return parsedPointInstruction;
            }
        }

        DesktopAction? firstCoordinateAction = desktopActionPlan.Actions.FirstOrDefault(action =>
            action.CoordinateX.HasValue && action.CoordinateY.HasValue);

        if (firstCoordinateAction is null)
        {
            return null;
        }

        return new PointInstruction
        {
            SpokenText = "",
            ElementLabel = firstCoordinateAction.Target?.ElementName ?? firstCoordinateAction.AppCommandName,
            ScreenNumber = firstCoordinateAction.CoordinateScreenNumber,
            PixelX = firstCoordinateAction.CoordinateX,
            PixelY = firstCoordinateAction.CoordinateY
        };
    }

    private static string DisplayOrNone(string value) =>
        string.IsNullOrWhiteSpace(value) ? "none" : value;

    // Moving around, copying, and formatting. All of these can be undone.
    private static bool IsEditingShortcut(DesktopAction action)
    {
        string shortcut = string.Join("+", (action.Keys ?? []).Select(key => key.Trim().ToLowerInvariant()));
        return shortcut is "ctrl+home" or "ctrl+end" or "ctrl+a" or "ctrl+c" or "ctrl+v" or "ctrl+z" or "ctrl+y"
            or "ctrl+b" or "ctrl+i" or "ctrl+u" or "ctrl+f" or "ctrl+l" or "ctrl+t" or "ctrl+n" or "ctrl+tab" or "ctrl+s"
            or "alt+left" or "alt+right" or "f5" or "f11";
    }

    private static bool IsSafeShortcutAction(DesktopAction action)
    {
        if (action.Keys is null || action.Keys.Length == 0)
        {
            return false;
        }

        string[] normalizedKeys = action.Keys
            .Select(key => key.Trim().ToLowerInvariant())
            .Where(key => key.Length > 0)
            .ToArray();

        if (normalizedKeys.Length == 1)
        {
            return normalizedKeys[0] is "space" or "pagedown" or "page_down" or "pgdn" or "pageup" or "page_up" or "pgup"
                or "down" or "up" or "left" or "right" or "home" or "end" or "tab" or "esc" or "escape";
        }

        return normalizedKeys.SequenceEqual(["shift", "space"])
            || normalizedKeys.SequenceEqual(["shift", "tab"]);
    }

    private void SetCurrentExecutionTarget(DesktopActionPlan desktopActionPlan)
    {
        DesktopAction? firstAction = desktopActionPlan.Actions.FirstOrDefault();
        if (firstAction is null)
        {
            return;
        }

        CurrentTargetAppSummary = firstAction.Target?.AppName
            ?? firstAction.Target?.WindowTitle
            ?? assistantMemorySnapshot.CurrentTaskMemory.ActiveAppName
            ?? "None";
        CurrentAppWorkflowSummary = firstAction.WorkflowName
            ?? firstAction.Target?.AppWorkflowName
            ?? (firstAction.ActionType == DesktopActionType.open_new_document ? "open_new_document" : "None");
        CurrentUiTargetSummary = firstAction.Target?.ElementName
            ?? firstAction.Target?.AutomationId
            ?? firstAction.AppCommandName
            ?? "None";
    }

    private void UpdateCurrentInteractionState(DesktopExecutionResult executionResult, DesktopActionPlan desktopActionPlan)
    {
        if (!string.IsNullOrWhiteSpace(executionResult.CurrentTargetApp))
        {
            CurrentTargetAppSummary = executionResult.CurrentTargetApp!;
        }
        else
        {
            SetCurrentExecutionTarget(desktopActionPlan);
        }

        if (!string.IsNullOrWhiteSpace(executionResult.CurrentWorkflowName))
        {
            CurrentAppWorkflowSummary = executionResult.CurrentWorkflowName!;
        }

        if (!string.IsNullOrWhiteSpace(executionResult.CurrentUiTarget))
        {
            CurrentUiTargetSummary = executionResult.CurrentUiTarget!;
        }
    }

    private void AppendExecutionTrace(string executionTraceEntry)
    {
        if (string.IsNullOrWhiteSpace(executionTraceEntry))
        {
            return;
        }

        executionTrace.Add(executionTraceEntry);
        while (executionTrace.Count > 15)
        {
            executionTrace.RemoveAt(0);
        }
    }

    private void AppendExecutionTraceRange(IEnumerable<string> executionTraceEntries)
    {
        foreach (string executionTraceEntry in executionTraceEntries)
        {
            AppendExecutionTrace(executionTraceEntry);
        }
    }

    private static DesktopObservation CreatePlanningObservation(
        DesktopObservation observation,
        IReadOnlyList<CompanionScreenCapture> selectedScreenCaptures,
        ReadingContext? reading)
    {
        return new DesktopObservation
        {
            OpenWindows = observation.OpenWindows,
            ForegroundWindow = observation.ForegroundWindow,
            InstalledAppMatches = observation.InstalledAppMatches,
            ActiveMediaSessions = observation.ActiveMediaSessions,
            SystemVolume = observation.SystemVolume,
            BrowserCandidates = observation.BrowserCandidates,
            ScreenCaptures = selectedScreenCaptures,
            TaskMemory = observation.TaskMemory,
            PreviousExecutionSummary = observation.PreviousExecutionSummary,
            DisplayCount = selectedScreenCaptures.Count,
            ActiveWindowUiSummary = observation.ActiveWindowUiSummary,
            TargetWindowUiSummary = observation.TargetWindowUiSummary,
            KnownWorkflowStates = observation.KnownWorkflowStates,
            BrowserPage = observation.BrowserPage,
            Reading = reading,
            InstalledMusicApps = observation.InstalledMusicApps,
            HasLightsConnected = observation.HasLightsConnected,
            LightNames = observation.LightNames,
            TvName = observation.TvName,
            TvAppNames = observation.TvAppNames
        };
    }

    private static string BuildTaskArchiveSummary(TaskMemory taskMemory)
    {
        if (string.IsNullOrWhiteSpace(taskMemory.CurrentGoal)
            && string.IsNullOrWhiteSpace(taskMemory.ActiveAppName)
            && string.IsNullOrWhiteSpace(taskMemory.LastActionSummary))
        {
            return "";
        }

        return $"goal={DisplayOrNone(taskMemory.CurrentGoal)}; app={DisplayOrNone(taskMemory.ActiveAppName)}; " +
            $"window={DisplayOrNone(taskMemory.ActiveWindowTitle)}; site={DisplayOrNone(taskMemory.TargetWebsite)}; " +
            $"media={DisplayOrNone(taskMemory.TargetMediaItem)}; last={DisplayOrNone(taskMemory.LastActionSummary)}";
    }

    private static IReadOnlyList<string> UpdateArchivedTaskSummaries(
        IReadOnlyList<string> archivedTaskSummaries,
        string previousTaskSummary,
        TaskMemory updatedTaskMemory)
    {
        string updatedTaskSummary = BuildTaskArchiveSummary(updatedTaskMemory);
        if (string.IsNullOrWhiteSpace(previousTaskSummary)
            || string.Equals(previousTaskSummary, updatedTaskSummary, StringComparison.OrdinalIgnoreCase))
        {
            return archivedTaskSummaries;
        }

        return archivedTaskSummaries
            .Append(previousTaskSummary)
            .Where(taskSummary => !string.IsNullOrWhiteSpace(taskSummary))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .TakeLast(12)
            .ToArray();
    }

    private void NotifyStateChanged()
    {
        if (System.Windows.Application.Current?.Dispatcher?.CheckAccess() == true)
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        System.Windows.Application.Current?.Dispatcher?.InvokeAsync(() =>
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
        });
    }
}
