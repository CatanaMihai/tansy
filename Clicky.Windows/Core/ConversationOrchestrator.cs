using System.Diagnostics;
using System.IO;
using System.Threading.Channels;
using Clicky.Windows.Configuration;
using Clicky.Windows.Contracts;
using Clicky.Windows.Infrastructure;
using Clicky.Windows.Models;
using Clicky.Windows.Models.Assistant;
using Clicky.Windows.Models.Desktop;
using Clicky.Windows.Models.Memory;
using Clicky.Windows.Services.Overlay;
using NoteOverlay = Clicky.Windows.Services.Overlay.NoteOverlayService;

namespace Clicky.Windows.Core;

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
    private readonly ISystemControlService systemControlService;
    private readonly ISpeechUnderstandingService speechUnderstandingService;
    private readonly IMemoryStore memoryStore;
    private readonly IIntentGateService intentGateService;
    private readonly IContextWindowPolicy contextWindowPolicy;
    private readonly RuntimeCapabilityProfile runtimeCapabilityProfile;
    private readonly List<ConversationHistoryEntry> conversationHistory = [];
    private readonly SemaphoreSlim interactionLock = new(1, 1);
    private readonly SemaphoreSlim confirmationSemaphore = new(0, 1);
    private NoteOverlay? noteOverlayService;
    private readonly Channel<QueuedTask> taskQueue = Channel.CreateBounded<QueuedTask>(
        new BoundedChannelOptions(10) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
    private readonly List<string> queuedInputLabels = [];
    private CancellationTokenSource queueCts = new();

    // Time given to the companion cursor to visibly travel to a target before the
    // underlying action fires, so a targeted execution never looks instant.
    private const int CompanionTravelDelayMilliseconds = 550;

    private AssistantMemorySnapshot assistantMemorySnapshot;
    private CancellationTokenSource? activeInteractionCancellationTokenSource;
    private CancellationTokenSource? confirmationListeningCts;
    private bool hasStarted;
    private bool isInteractionLockHeld;
    private bool isWaitingForVoiceConfirmation;
    private bool confirmationApproved;
    private string lastExecutionSummary = "";
    private readonly List<string> executionTrace = [];
    private Stopwatch? activeInteractionStopwatch;

    // Wake word + continuous conversation (plan §5).
    private readonly IWakeWordService? wakeWordService;
    private readonly AssistantInteractionOptions interactionOptions;
    private TaskCompletionSource? turnCompletionSource;
    private CancellationTokenSource? continuousModeCts;
    private bool isContinuousConversationRunning;
    private bool stopPhraseRequested;
    private bool isSpeechPlaybackActive;
    private bool isListeningAudioDucked;
    private SystemVolumeInfo? duckedSystemVolumeSnapshot;
    private static readonly string[] StopPhrases = ["clicky stop", "stop listening", "cancel that", "stop clicky"];

    public event EventHandler? StateChanged;
    public event EventHandler<ActivityLogEntry>? ActivityLogged;
    public event EventHandler? QueueChanged;

    public CompanionVoiceState VoiceState { get; private set; } = CompanionVoiceState.Idle;
    public string LastTranscript { get; private set; } = "Press Ctrl + Alt to talk to Clicky.";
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
    public string StatusDetail { get; private set; } = "Use the checks below, then start Clicky.";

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
        ISystemControlService initializedSystemControlService,
        ISpeechUnderstandingService initializedSpeechUnderstandingService,
        IMemoryStore initializedMemoryStore,
        IIntentGateService initializedIntentGateService,
        IContextWindowPolicy initializedContextWindowPolicy,
        RuntimeCapabilityProfile initializedRuntimeCapabilityProfile,
        IWakeWordService? initializedWakeWordService,
        AssistantInteractionOptions initializedInteractionOptions,
        string configuredWorkerBaseUrl,
        string workerConfigSourceDescription,
        NoteOverlay? initializedNoteOverlayService = null)
    {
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
        systemControlService = initializedSystemControlService;
        speechUnderstandingService = initializedSpeechUnderstandingService;
        memoryStore = initializedMemoryStore;
        intentGateService = initializedIntentGateService;
        contextWindowPolicy = initializedContextWindowPolicy;
        runtimeCapabilityProfile = initializedRuntimeCapabilityProfile;
        wakeWordService = initializedWakeWordService;
        interactionOptions = initializedInteractionOptions;
        ConfiguredWorkerBaseUrl = configuredWorkerBaseUrl;
        WorkerConfigSourceDescription = workerConfigSourceDescription;

        assistantMemorySnapshot = memoryStore.Load();

        transcriptionProvider.PartialTranscriptUpdated += HandlePartialTranscriptUpdated;
        speechPlaybackClient.PlaybackStarted += HandleSpeechPlaybackStarted;
        speechPlaybackClient.PlaybackCompleted += HandleSpeechPlaybackCompleted;
        globalPushToTalkService.PushToTalkPressed += HandlePushToTalkPressed;
        globalPushToTalkService.PushToTalkReleased += HandlePushToTalkReleased;

        if (wakeWordService is not null)
        {
            wakeWordService.WakeWordDetected += HandleWakeWordDetected;
            wakeWordService.StopPhraseDetected += HandleStopPhraseDetected;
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
            StatusHeadline = "Clicky is not ready yet.";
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

        StatusHeadline = "Clicky is listening in the background.";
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

        stopPhraseRequested = true;
        continuousModeCts?.Cancel();
        activeInteractionCancellationTokenSource?.Cancel();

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
        StatusHeadline = "Clicky is paused.";
        StatusDetail = "You can start it again from the tray or this window.";
        NotifyStateChanged();
    }

    public async Task RefreshPermissionsAsync()
    {
        PermissionSnapshot = await permissionService.GetPermissionSnapshotAsync(CancellationToken.None);

        if (PermissionSnapshot.IsReady)
        {
            StatusHeadline = hasStarted
                ? "Clicky is listening in the background."
                : "Clicky is ready.";
            StatusDetail = hasStarted
                ? "Hold Ctrl + Alt anywhere on Windows to talk."
                : "Start Clicky when you are ready to test the Windows flow.";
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
        StatusDetail = "Clicky kept long-term preferences but forgot the active task.";
        NotifyStateChanged();
    }

    public void ClearSessionMemory()
    {
        memoryStore.ClearSession();
        assistantMemorySnapshot = memoryStore.Load();
        StatusHeadline = "Session memory cleared.";
        StatusDetail = "Clicky forgot the current task and recent turns.";
        NotifyStateChanged();
    }

    public void ClearLongTermMemory()
    {
        memoryStore.ClearLongTermMemory();
        assistantMemorySnapshot = memoryStore.Load();
        StatusHeadline = "Long-term memory cleared.";
        StatusDetail = "Clicky forgot app preferences and recent cross-session targets.";
        NotifyStateChanged();
    }

    public void ConfirmPendingAction()
    {
        if (VoiceState != CompanionVoiceState.ConfirmationPending)
        {
            return;
        }

        confirmationApproved = true;
        isWaitingForVoiceConfirmation = false;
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
        isWaitingForVoiceConfirmation = false;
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

        // Check for cancel intent — drain the queue immediately.
        if (text.Contains("cancel", StringComparison.OrdinalIgnoreCase)
            || text.Contains("stop", StringComparison.OrdinalIgnoreCase)
            || text.Contains("nevermind", StringComparison.OrdinalIgnoreCase)
            || text.Contains("forget it", StringComparison.OrdinalIgnoreCase))
        {
            queueCts.Cancel();
            queuedInputLabels.Clear();
            activeInteractionCancellationTokenSource?.Cancel();
            QueueChanged?.Invoke(this, EventArgs.Empty);
            queueCts = new CancellationTokenSource();
            _ = Task.Run(() => ProcessQueueAsync(queueCts.Token));
            return;
        }

        queuedInputLabels.Add(text);
        QueueChanged?.Invoke(this, EventArgs.Empty);
        await taskQueue.Writer.WriteAsync(new QueuedTask { Input = text, InputMode = "typed", Confidence = 1.0 });
    }

    private async Task ProcessQueueAsync(CancellationToken cancellationToken)
    {
        await foreach (QueuedTask task in taskQueue.Reader.ReadAllAsync(cancellationToken))
        {
            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            queuedInputLabels.Remove(task.Input);
            QueueChanged?.Invoke(this, EventArgs.Empty);

            await ExecuteTypedTurnAsync(task.Input, cancellationToken);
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

            LatestTranscriptConfidence = 1.0;
            AssistantConfidenceSummary = $"{runtimeCapabilityProfile.RuntimeMode} {runtimeCapabilityProfile.QualitySummary}; typed input (confidence 1.00)";
            AppendExecutionTrace($"typed input locked: {text}");
            NotifyStateChanged();

            IReadOnlyList<CompanionScreenCapture> screenCaptures = await screenCaptureService.CaptureAllScreensAsync(cancellationToken);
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
                isContinuousConversationRunning);
            TokenSavingModeSummary = contextWindowSnapshot.TokenSavingSummary;
            ContextWindowModeSummary = $"{contextWindowSnapshot.ContextWindowMode} (typed input)";

            StatusHeadline = "Planning actions...";
            StatusDetail = "Clicky is deciding what to do.";
            CloudPlannerModeSummary = runtimeCapabilityProfile.RuntimeMode != "local" ? "fast planner" : "local planner";
            NotifyStateChanged();

            DesktopObservation planningObservation = CreatePlanningObservation(observation, contextWindowSnapshot.SelectedScreenCaptures);
            AssistantPlanResponse planResponse = await desktopPlanningClient.PlanActionsAsync(
                new DesktopPlanningRequest
                {
                    TranscriptText = text,
                    RawTranscriptText = text,
                    TranscriptConfidence = 1.0,
                    InterpretedIntentSummary = $"typed: {text}",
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
                    PlannerMode = "fast_planner"
                },
                onNarrationUpdate: update =>
                {
                    VoiceState = CompanionVoiceState.Responding;
                    StreamingResponseText = update.FullText;
                    NotifyStateChanged();
                },
                cancellationToken);

            TargetResolutionSummary = BuildTargetResolutionSummary(planResponse);
            SetCurrentExecutionTarget(planResponse.Plan);
            AppendExecutionTrace($"planner produced {planResponse.Plan.Actions.Count} action(s)");
            NotifyStateChanged();

            if (ShouldRequireConfirmation(planResponse, speechUnderstandingResult)
                && !await RequestConfirmationAsync(planResponse, speechUnderstandingResult.Confidence, cancellationToken))
            {
                LogActivity("action cancelled by user", false);
                await FinishTurnAsync(
                    speechUnderstandingResult,
                    screenCaptures,
                    "okay, i won't do that.",
                    false,
                    DesktopActionPlan.Empty,
                    "user cancelled the requested action.",
                    cancellationToken);
                return;
            }

            if (planResponse.Plan.Actions.Count > 0)
            {
                VoiceState = CompanionVoiceState.Executing;
                StatusHeadline = "Executing...";
                StatusDetail = $"Running {planResponse.Plan.Actions.Count} action(s).";
                NotifyStateChanged();

                PointInstruction? executionCursorPoint = ResolveExecutionCursorPoint(planResponse, planResponse.Plan);
                if (executionCursorPoint?.HasCoordinate == true)
                {
                    await overlayPointerService.ShowExecutingAtAsync(executionCursorPoint, screenCaptures, cancellationToken);
                    await Task.Delay(CompanionTravelDelayMilliseconds, cancellationToken);
                }
                else
                {
                    await overlayPointerService.ShowExecutingAsync(cancellationToken);
                }

                DesktopExecutionResult executionResult = await desktopActionExecutor.ExecutePlanAsync(
                    planResponse.Plan,
                    observation,
                    cancellationToken);
                AppendExecutionTraceRange(executionResult.CompletedActionSummaries);
                UpdateCurrentInteractionState(executionResult, planResponse.Plan);
                LastVerificationSummary = executionResult.VerificationSummary;

                string executionSpokenText = !string.IsNullOrWhiteSpace(executionResult.SpokenOutcome)
                    ? executionResult.SpokenOutcome
                    : planResponse.SpokenResponse;

                await FinishTurnAsync(
                    speechUnderstandingResult,
                    screenCaptures,
                    executionSpokenText,
                    executionResult.WasSuccessful,
                    planResponse.Plan,
                    executionResult.VerificationSummary,
                    cancellationToken);
                return;
            }

            PointInstruction? pointInstruction = planResponse.PointInstruction is null
                ? null
                : PointInstructionParser.Parse(planResponse.PointInstruction);
            if (pointInstruction?.HasCoordinate == true)
            {
                await overlayPointerService.PointToAsync(pointInstruction, screenCaptures, cancellationToken);
            }

            await FinishTurnAsync(
                speechUnderstandingResult,
                screenCaptures,
                string.IsNullOrWhiteSpace(planResponse.SpokenResponse) ? "done." : planResponse.SpokenResponse,
                true,
                planResponse.Plan,
                planResponse.ResolvedContextSummary,
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            VoiceState = CompanionVoiceState.Idle;
            NotifyStateChanged();
        }
        catch (Exception exception)
        {
            ClickyWindowsLogger.LogException("ConversationOrchestrator.ExecuteTypedTurnAsync", exception);
            VoiceState = CompanionVoiceState.Error;
            LastTranscript = exception.Message;
            StatusHeadline = "Clicky encountered an error with the typed input.";
            NotifyStateChanged();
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
        if (isWaitingForVoiceConfirmation)
        {
            try
            {
                confirmationListeningCts = new CancellationTokenSource();
                LastTranscript = "Starting microphone for confirmation...";
                StatusHeadline = "Starting microphone...";
                StatusDetail = "Getting ready to hear your confirmation.";
                NotifyStateChanged();
                await overlayPointerService.ShowProcessingAsync(confirmationListeningCts.Token);
                await transcriptionProvider.StartStreamingSessionAsync(confirmationListeningCts.Token);
                DuckSystemAudioForListening();
                LastTranscript = "Say 'yes' to confirm or 'no' to cancel...";
                StatusHeadline = "Listening for confirmation...";
                StatusDetail = "Say 'yes' to confirm or 'no' to cancel.";
                NotifyStateChanged();
                await overlayPointerService.ShowListeningAsync(confirmationListeningCts.Token);
            }
            catch (Exception exception)
            {
                ClickyWindowsLogger.LogException("HandlePushToTalkPressed (confirmation)", exception);
                RestoreSystemAudioAfterListening();
            }
            return;
        }

        bool interruptedSpeech = await InterruptAssistantSpeechIfActiveAsync();
        if (!await interactionLock.WaitAsync(interruptedSpeech ? 1500 : 0))
        {
            return;
        }

        isInteractionLockHeld = true;

        // Free the microphone from the always-on wake recognizer during a hardware
        // push-to-talk turn (continuous mode pauses it separately).
        if (!isContinuousConversationRunning)
        {
            wakeWordService?.Pause();
        }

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
            DuckSystemAudioForListening();

            VoiceState = CompanionVoiceState.Processing;
            LastTranscript = "Listening...";
            StatusHeadline = "Starting microphone...";
            StatusDetail = "Keep holding Ctrl + Alt while you speak.";
            NotifyStateChanged();
            await overlayPointerService.ShowListeningAsync(activeInteractionCancellationTokenSource.Token);
        }
        catch (Exception exception)
        {
            ClickyWindowsLogger.LogException("HandlePushToTalkPressed", exception);
            RestoreSystemAudioAfterListening();
            VoiceState = CompanionVoiceState.Error;
            LastTranscript = exception.Message;
            StatusHeadline = "Clicky could not start listening.";
            StatusDetail = "Check microphone access and then refresh the readiness checklist.";
            NotifyStateChanged();
            ReleaseInteractionLockIfHeld();
        }
    }

    private async void HandlePushToTalkReleased(object? sender, EventArgs e)
    {
        if (isWaitingForVoiceConfirmation && confirmationListeningCts is not null)
        {
            await HandleConfirmationReleaseAsync();
            return;
        }

        if (activeInteractionCancellationTokenSource is null)
        {
            return;
        }

        CancellationToken cancellationToken = activeInteractionCancellationTokenSource.Token;

        try
        {
            VoiceState = CompanionVoiceState.Processing;
            StatusHeadline = "Processing your request...";
            StatusDetail = "Finalizing transcript and capturing screens.";
            LatencyStatusSummary = "finalizing transcript and preparing desktop observation.";
            NotifyStateChanged();

            await overlayPointerService.ShowProcessingAsync(cancellationToken);

            FinalTranscriptResult finalTranscriptResult = await transcriptionProvider.StopStreamingSessionAsync(cancellationToken);
            RestoreSystemAudioAfterListening();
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

            // Whisper has no live text, so "Clicky stop" is first readable here.
            if (isContinuousConversationRunning && ContainsStopPhrase(finalTranscriptResult.Text))
            {
                stopPhraseRequested = true;
                return;
            }

            if (speechUnderstandingResult.IsLowConfidence)
            {
                await HandleLowConfidenceTranscriptAsync(speechUnderstandingResult, cancellationToken);
                return;
            }

            IReadOnlyList<CompanionScreenCapture> screenCaptures = await screenCaptureService.CaptureAllScreensAsync(cancellationToken);
            if (screenCaptures.Count == 0)
            {
                throw new InvalidOperationException("Clicky could not capture any displays on Windows.");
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
                isContinuousConversationRunning);
            TokenSavingModeSummary = contextWindowSnapshot.TokenSavingSummary;
            ContextWindowModeSummary = $"{contextWindowSnapshot.ContextWindowMode} ({(contextWindowSnapshot.ReusedTaskContext ? "reused task context" : "fresh task context")})";

            IntentGateDecision intentGateDecision = await intentGateService.EvaluateAsync(
                speechUnderstandingResult,
                observation,
                planningTaskMemory,
                assistantMemorySnapshot.LongTermMemory,
                isContinuousConversationRunning,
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
            StatusDetail = "Clicky is deciding what to do.";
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
                DesktopObservation planningObservation = CreatePlanningObservation(observation, contextWindowSnapshot.SelectedScreenCaptures);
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
                        PlannerMode = "fast_planner"
                    },
                    onNarrationUpdate: update =>
                    {
                        VoiceState = CompanionVoiceState.Responding;
                        StreamingResponseText = update.FullText;
                        NotifyStateChanged();
                    },
                    cancellationToken);
            }

            TargetResolutionSummary = BuildTargetResolutionSummary(planResponse);
            SetCurrentExecutionTarget(planResponse.Plan);
            AppendExecutionTrace($"planner produced {planResponse.Plan.Actions.Count} action(s)");
            NotifyStateChanged();

            if (ShouldRequireConfirmation(planResponse, speechUnderstandingResult))
            {
                bool approved = await RequestConfirmationAsync(planResponse, speechUnderstandingResult.Confidence, cancellationToken);
                if (!approved)
                {
                    string deniedResponse = "okay, i won't do that.";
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
                executionResult = new DesktopExecutionResult
                {
                    WasSuccessful = executionResult.WasSuccessful && wasVerified,
                    SpokenOutcome = executionResult.SpokenOutcome,
                    FailedActionType = executionResult.FailedActionType,
                    FailureReason = executionResult.FailureReason,
                    NeedsRepair = executionResult.NeedsRepair || !wasVerified,
                    VerificationSummary = verificationSummary,
                    CompletedActionSummaries = executionResult.CompletedActionSummaries,
                    CurrentTargetApp = executionResult.CurrentTargetApp,
                    CurrentWorkflowName = executionResult.CurrentWorkflowName,
                    CurrentUiTarget = executionResult.CurrentUiTarget
                };
                LastVerificationSummary = verificationSummary;

                if (!executionResult.WasSuccessful && executionResult.NeedsRepair)
                {
                    executionResult = await TryRepairAsync(
                        speechUnderstandingResult,
                        planResponse,
                        screenCaptures,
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
                string executionSpokenText = !string.IsNullOrWhiteSpace(executionResult.SpokenOutcome)
                    ? executionResult.SpokenOutcome
                    : planResponse.SpokenResponse;

                await FinishTurnAsync(
                    speechUnderstandingResult,
                    screenCaptures,
                    executionSpokenText,
                    executionResult.WasSuccessful,
                    planResponse.Plan,
                    executionResult.VerificationSummary,
                    cancellationToken);
                return;
            }

            string spokenResponse = string.IsNullOrWhiteSpace(planResponse.SpokenResponse)
                ? "i'm not confident enough to act on that yet."
                : planResponse.SpokenResponse;

            PointInstruction pointInstruction = planResponse.PointInstruction is not null
                ? PointInstructionParser.Parse(planResponse.PointInstruction)
                : PointInstructionParser.Parse(spokenResponse);

            if (string.IsNullOrWhiteSpace(pointInstruction.SpokenText))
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

            if (pointInstruction.HasCoordinate)
            {
                await overlayPointerService.PointToAsync(pointInstruction, screenCaptures, cancellationToken);
            }

            await FinishTurnAsync(
                speechUnderstandingResult,
                screenCaptures,
                pointInstruction.SpokenText,
                true,
                planResponse.Plan,
                planResponse.ResolvedContextSummary,
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            ClickyWindowsLogger.Log("HandlePushToTalkReleased: operation cancelled.");
            RestoreSystemAudioAfterListening();
            VoiceState = CompanionVoiceState.Idle;
            StatusHeadline = "Clicky stopped the current interaction.";
            StatusDetail = "You can try again immediately.";
            NotifyStateChanged();
        }
        catch (Exception exception)
        {
            ClickyWindowsLogger.LogException("HandlePushToTalkReleased", exception);
            RestoreSystemAudioAfterListening();
            VoiceState = CompanionVoiceState.Error;
            LastTranscript = exception.Message;
            StatusHeadline = "Clicky hit a Windows-side error.";
            StatusDetail = $"See log: {ClickyWindowsLogger.LogFilePath}";
            NotifyStateChanged();
        }
        finally
        {
            RestoreSystemAudioAfterListening();
            PendingConfirmation = null;
            await overlayPointerService.HideAsync(CancellationToken.None);
            activeInteractionCancellationTokenSource = null;
            ReleaseInteractionLockIfHeld();

            // Resume the wake recognizer after a plain push-to-talk turn. In
            // continuous mode the conversation driver owns pause/resume instead.
            if (!isContinuousConversationRunning && hasStarted)
            {
                wakeWordService?.Resume();
            }

            // Signal any awaiting continuous-conversation driver that this turn is done.
            turnCompletionSource?.TrySetResult();
        }
    }

    private async Task HandleConfirmationReleaseAsync()
    {
        try
        {
            FinalTranscriptResult finalTranscriptResult = await transcriptionProvider.StopStreamingSessionAsync(confirmationListeningCts!.Token);
            RestoreSystemAudioAfterListening();
            string answer = finalTranscriptResult.Text.ToLowerInvariant().Trim();
            confirmationApproved = answer.Contains("yes") || answer.Contains("yeah") || answer.Contains("yep") || answer.Contains("confirm") || answer.Contains("do it");
            LastTranscript = finalTranscriptResult.Text;
            NotifyStateChanged();
            if (confirmationSemaphore.CurrentCount == 0)
            {
                confirmationSemaphore.Release();
            }
        }
        catch (Exception exception)
        {
            ClickyWindowsLogger.LogException("HandlePushToTalkReleased (confirmation)", exception);
            RestoreSystemAudioAfterListening();
            confirmationApproved = false;
            if (confirmationSemaphore.CurrentCount == 0)
            {
                confirmationSemaphore.Release();
            }
        }
        finally
        {
            RestoreSystemAudioAfterListening();
            confirmationListeningCts = null;
        }
    }

    private async Task HandleLowConfidenceTranscriptAsync(
        SpeechUnderstandingResult speechUnderstandingResult,
        CancellationToken cancellationToken)
    {
        string clarificationPrompt = speechUnderstandingResult.Alternatives.Count > 0
            ? $"i'm not fully sure i heard that right. did you mean: {string.Join(" or ", speechUnderstandingResult.Alternatives)}?"
            : "i'm not confident i understood that. please say it again a little more clearly.";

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

        string confirmationPrompt =
            $"should i {actionSummary.Replace("_", " ")} on {targetDescription}? just say yes or no.";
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
        for (int attempt = 0; attempt < 3 && !cancellationToken.IsCancellationRequested; attempt++)
        {
            string answer = "";
            try
            {
                await overlayPointerService.ShowListeningAsync(cancellationToken);
                await transcriptionProvider.StartStreamingSessionAsync(cancellationToken);
                bool gotSpeech = await WaitForUtteranceEndAsync(cancellationToken, cancellationToken);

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
                ClickyWindowsLogger.LogException("ConversationOrchestrator.ListenForSpokenConfirmationAsync", exception);
                return;
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            bool saidNo = answer.Contains("no") || answer.Contains("don't") || answer.Contains("cancel") || answer.Contains("nope") || answer.Contains("stop");
            bool saidYes = answer.Contains("yes") || answer.Contains("yeah") || answer.Contains("yep") || answer.Contains("confirm") || answer.Contains("do it") || answer.Contains("go ahead") || answer.Contains("sure") || answer.Contains("please do");

            if (saidYes || saidNo)
            {
                confirmationApproved = saidYes && !saidNo;
                if (confirmationSemaphore.CurrentCount == 0)
                {
                    confirmationSemaphore.Release();
                }
                return;
            }

            // Unclear answer — prompt once more and retry.
            await SpeakSafelyAsync("sorry, was that a yes or a no?", cancellationToken);
        }
    }

    private async Task<DesktopExecutionResult> TryRepairAsync(
        SpeechUnderstandingResult speechUnderstandingResult,
        AssistantPlanResponse originalPlanResponse,
        IReadOnlyList<CompanionScreenCapture> screenCaptures,
        TaskMemory planningTaskMemory,
        CancellationToken cancellationToken)
    {
        ClickyWindowsLogger.Log("ConversationOrchestrator: attempting plan repair.");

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
            isContinuousConversationRunning);

        AssistantPlanResponse repairedPlanResponse = await desktopPlanningClient.PlanActionsAsync(
            new DesktopPlanningRequest
            {
                TranscriptText = speechUnderstandingResult.NormalizedTranscript,
                RawTranscriptText = speechUnderstandingResult.RawTranscript,
                TranscriptConfidence = speechUnderstandingResult.Confidence,
                InterpretedIntentSummary = $"repair requested after: {originalPlanResponse.ResolvedContextSummary}",
                ConversationSummary = contextWindowSnapshot.ConversationSummary,
                ContextWindowMode = "repair_" + contextWindowSnapshot.ContextWindowMode,
                ScreenSelectionMode = contextWindowSnapshot.ScreenSelectionMode,
                TokenSavingModeEnabled = contextWindowSnapshot.TokenSavingModeEnabled,
                ReusedTaskContext = contextWindowSnapshot.ReusedTaskContext,
                Observation = CreatePlanningObservation(refreshedObservation, contextWindowSnapshot.SelectedScreenCaptures),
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
            SpokenOutcome = repairedExecutionResult.SpokenOutcome,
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
        CancellationToken cancellationToken)
    {
        lastExecutionSummary = verificationSummary;
        StreamingResponseText = spokenResponse;
        StatusHeadline = wasSuccessful ? "Clicky is ready for the next question." : "Clicky needs a clearer next step.";
        StatusDetail = verificationSummary;
        LastVerificationSummary = verificationSummary;
        activeInteractionStopwatch?.Stop();
        if (activeInteractionStopwatch is not null)
        {
            LatencyStatusSummary = $"completed in {activeInteractionStopwatch.ElapsedMilliseconds} ms.";
        }
        AppendExecutionTrace($"verification: {verificationSummary}");
        NotifyStateChanged();

        await overlayPointerService.ShowResponseTextAsync(spokenResponse, cancellationToken);
        await SpeakSafelyAsync(spokenResponse, cancellationToken);

        // Auto-show explanatory responses as a persistent floating note so they don't disappear.
        bool isExplanation = desktopActionPlan.Actions.Count == 0 && spokenResponse.Length > 60
            && !string.Equals(spokenResponse, "done.", StringComparison.OrdinalIgnoreCase);
        if (isExplanation)
        {
            noteOverlayService?.ShowNote("Clicky", spokenResponse);
        }

        UpdateMemory(speechUnderstandingResult, spokenResponse, wasSuccessful, desktopActionPlan, screenCaptures, verificationSummary);
        AddToHistory(speechUnderstandingResult.NormalizedTranscript, spokenResponse);
        LogActivity(spokenResponse, wasSuccessful);

        VoiceState = CompanionVoiceState.Idle;
        if (hasStarted)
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
                        && refreshedObservation.OpenWindows.Any(window =>
                            window.ProcessName.Contains(desktopAction.Target.AppName, StringComparison.OrdinalIgnoreCase)
                            || window.Title.Contains(desktopAction.Target.AppName, StringComparison.OrdinalIgnoreCase)))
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

            verificationNote = "i could not verify that the visible browser target changed after the click.";
            return false;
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
            DesktopActionType.restore_window => true,
            DesktopActionType.maximize_window => true,
            DesktopActionType.open_url => true,
            DesktopActionType.browser_search => true,
            DesktopActionType.browser_open_youtube_video => true,
            DesktopActionType.switch_browser_tab => true,
            DesktopActionType.click_visible_target => true,
            DesktopActionType.scroll_surface => true,
            DesktopActionType.set_system_volume => true,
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
            ClickyWindowsLogger.Log("ConversationOrchestrator.SpeakSafelyAsync: playback cancelled.");
        }
        catch (Exception exception)
        {
            ClickyWindowsLogger.LogException("ConversationOrchestrator.SpeakSafelyAsync", exception);
            StatusHeadline = "Voice playback failed, but the response text is still available.";
            StatusDetail = exception.Message;
            NotifyStateChanged();
        }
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

    private void HandleSpeechPlaybackStarted(object? sender, EventArgs e)
    {
        isSpeechPlaybackActive = true;
    }

    private void HandleSpeechPlaybackCompleted(object? sender, EventArgs e)
    {
        isSpeechPlaybackActive = false;
    }

    private async Task<bool> InterruptAssistantSpeechIfActiveAsync()
    {
        if (!isSpeechPlaybackActive || activeInteractionCancellationTokenSource is null)
        {
            return false;
        }

        try
        {
            activeInteractionCancellationTokenSource.Cancel();
            await speechPlaybackClient.StopAsync(CancellationToken.None);
            await Task.Delay(100);
            return true;
        }
        catch (Exception exception)
        {
            ClickyWindowsLogger.LogException("ConversationOrchestrator.InterruptAssistantSpeechIfActiveAsync", exception);
            return false;
        }
    }

    private void DuckSystemAudioForListening()
    {
        if (isListeningAudioDucked)
        {
            return;
        }

        SystemVolumeInfo currentVolume = systemControlService.GetCurrentVolume();
        duckedSystemVolumeSnapshot = currentVolume;

        if (currentVolume.IsMuted || currentVolume.VolumePercent <= 18)
        {
            return;
        }

        int duckedVolume = Math.Max(12, (int)Math.Round(currentVolume.VolumePercent * 0.35));
        if (duckedVolume >= currentVolume.VolumePercent)
        {
            return;
        }

        systemControlService.SetVolume(duckedVolume);
        isListeningAudioDucked = true;
    }

    private void RestoreSystemAudioAfterListening()
    {
        if (!isListeningAudioDucked || duckedSystemVolumeSnapshot is null)
        {
            return;
        }

        systemControlService.SetVolume(duckedSystemVolumeSnapshot.VolumePercent);
        systemControlService.SetMute(duckedSystemVolumeSnapshot.IsMuted);
        duckedSystemVolumeSnapshot = null;
        isListeningAudioDucked = false;
    }

    private void ReleaseInteractionLockIfHeld()
    {
        if (isInteractionLockHeld)
        {
            interactionLock.Release();
            isInteractionLockHeld = false;
        }
    }

    // ── Wake word + continuous conversation (plan §5) ─────────────────────

    private async void HandleWakeWordDetected(object? sender, EventArgs e)
    {
        if (!hasStarted || isContinuousConversationRunning)
        {
            return;
        }

        // Skip if a push-to-talk turn is already in progress (lock held).
        if (interactionLock.CurrentCount == 0)
        {
            return;
        }

        ClickyWindowsLogger.Log("ConversationOrchestrator: wake word detected, opening conversation.");
        await RunWakeConversationAsync();
    }

    private void HandleStopPhraseDetected(object? sender, EventArgs e)
    {
        ClickyWindowsLogger.Log("ConversationOrchestrator: stop phrase detected.");
        stopPhraseRequested = true;
        continuousModeCts?.Cancel();
        activeInteractionCancellationTokenSource?.Cancel();
    }

    private async Task RunWakeConversationAsync()
    {
        isContinuousConversationRunning = true;
        stopPhraseRequested = false;
        continuousModeCts = new CancellationTokenSource();

        // The wake recognizer and the full transcription pipeline both want the
        // microphone — pause wake detection for the duration of the conversation.
        wakeWordService?.Pause();

        try
        {
            bool firstTurn = true;
            while (hasStarted && !stopPhraseRequested && !continuousModeCts.IsCancellationRequested)
            {
                bool gotSpeech = await RunOneAutoTurnAsync(firstTurn, continuousModeCts.Token);
                firstTurn = false;

                if (!gotSpeech || stopPhraseRequested || !interactionOptions.ContinuousConversationEnabled)
                {
                    break;
                }
            }
        }
        catch (Exception exception)
        {
            ClickyWindowsLogger.LogException("ConversationOrchestrator.RunWakeConversationAsync", exception);
        }
        finally
        {
            isContinuousConversationRunning = false;
            continuousModeCts?.Dispose();
            continuousModeCts = null;

            if (hasStarted)
            {
                StatusHeadline = "Clicky is listening in the background.";
                StatusDetail = $"Say \"{interactionOptions.WakeWord}\" or hold Ctrl + Alt to talk.";
                VoiceState = CompanionVoiceState.Idle;
                NotifyStateChanged();
                await overlayPointerService.ShowStandbyAsync(CancellationToken.None);
                wakeWordService?.Resume();
            }
        }
    }

    // Run a single auto-endpointed turn: start listening, wait for the user to
    // finish speaking (silence), then reuse the push-to-talk processing pipeline.
    private async Task<bool> RunOneAutoTurnAsync(bool firstTurn, CancellationToken continuousToken)
    {
        if (!await interactionLock.WaitAsync(0))
        {
            return false;
        }

        isInteractionLockHeld = true;
        CancellationTokenSource cts = new();
        activeInteractionCancellationTokenSource = cts;

        try
        {
            activeInteractionStopwatch = Stopwatch.StartNew();
            executionTrace.Clear();
            executionTrace.Add(firstTurn ? "wake word opened conversation" : "continuing conversation");

            VoiceState = CompanionVoiceState.Processing;
            StreamingResponseText = "";
            LastTranscript = firstTurn ? "Starting microphone..." : "Starting microphone for your follow-up...";
            StatusHeadline = "Starting microphone...";
            StatusDetail = interactionOptions.ContinuousConversationEnabled
                ? "Speak now — say \"Clicky stop\" to end."
                : "Speak now.";
            NotifyStateChanged();

            await overlayPointerService.ShowProcessingAsync(cts.Token);
            await transcriptionProvider.StartStreamingSessionAsync(cts.Token);
            DuckSystemAudioForListening();
            VoiceState = CompanionVoiceState.Listening;
            LastTranscript = firstTurn ? "Listening..." : "Listening for your follow-up...";
            StatusHeadline = "Listening...";
            StatusDetail = interactionOptions.ContinuousConversationEnabled
                ? "Speak now - say \"Clicky stop\" to end."
                : "Speak now.";
            NotifyStateChanged();
            await overlayPointerService.ShowListeningAsync(cts.Token);

            bool gotSpeech = await WaitForUtteranceEndAsync(cts.Token, continuousToken);

            if (!gotSpeech || stopPhraseRequested || ContainsStopPhrase(LastTranscript))
            {
                if (ContainsStopPhrase(LastTranscript))
                {
                    stopPhraseRequested = true;
                }

                await transcriptionProvider.CancelStreamingSessionAsync(CancellationToken.None);
                RestoreSystemAudioAfterListening();
                activeInteractionCancellationTokenSource = null;
                ReleaseInteractionLockIfHeld();
                return false;
            }

            // Hand off to the existing release pipeline, which stops the stream,
            // plans, executes, finishes the turn, and (in its finally) releases the
            // lock and signals turnCompletionSource.
            turnCompletionSource = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            HandlePushToTalkReleased(this, EventArgs.Empty);
            await turnCompletionSource.Task;
            turnCompletionSource = null;
            return true;
        }
        catch (Exception exception)
        {
            ClickyWindowsLogger.LogException("ConversationOrchestrator.RunOneAutoTurnAsync", exception);
            try
            {
                await transcriptionProvider.CancelStreamingSessionAsync(CancellationToken.None);
            }
            catch
            {
                // best effort
            }

            RestoreSystemAudioAfterListening();
            activeInteractionCancellationTokenSource = null;
            ReleaseInteractionLockIfHeld();
            return false;
        }
    }

    // Auto-endpoint detection: watch the live transcript and decide the user has
    // finished once speech has been seen and then pauses for a short window.
    private async Task<bool> WaitForUtteranceEndAsync(CancellationToken sessionToken, CancellationToken continuousToken)
    {
        TimeSpan silenceWindow = TimeSpan.FromMilliseconds(1300);
        TimeSpan noSpeechTimeout = TimeSpan.FromSeconds(Math.Max(4, interactionOptions.ContinuousTimeoutSeconds));
        TimeSpan maxUtterance = TimeSpan.FromSeconds(22);

        DateTime start = DateTime.UtcNow;
        DateTime lastChange = DateTime.UtcNow;
        string lastSeen = "";
        bool gotSpeech = false;

        while (true)
        {
            if (sessionToken.IsCancellationRequested || continuousToken.IsCancellationRequested || stopPhraseRequested)
            {
                return gotSpeech;
            }

            try
            {
                await Task.Delay(150, sessionToken);
            }
            catch (OperationCanceledException)
            {
                return gotSpeech;
            }

            string current = LastTranscript;
            bool meaningful = !string.IsNullOrWhiteSpace(current)
                && !current.StartsWith("Listening", StringComparison.OrdinalIgnoreCase)
                && !current.StartsWith("Recording locally for Whisper", StringComparison.OrdinalIgnoreCase);

            if (meaningful && !string.Equals(current, lastSeen, StringComparison.Ordinal))
            {
                lastSeen = current;
                lastChange = DateTime.UtcNow;
                gotSpeech = true;
            }

            DateTime now = DateTime.UtcNow;
            if (gotSpeech && now - lastChange >= silenceWindow)
            {
                return true;
            }

            if (!gotSpeech && now - start >= noSpeechTimeout)
            {
                return false;
            }

            if (gotSpeech && now - start >= maxUtterance)
            {
                return true;
            }
        }
    }

    private static bool ContainsStopPhrase(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        // Whisper adds punctuation, for example "Clicky, stop."
        string lowered = new(text.ToLowerInvariant().Where(character => !char.IsPunctuation(character)).ToArray());
        return StopPhrases.Any(stopPhrase => lowered.Contains(stopPhrase));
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
        IReadOnlyList<CompanionScreenCapture> selectedScreenCaptures)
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
            KnownWorkflowStates = observation.KnownWorkflowStates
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
