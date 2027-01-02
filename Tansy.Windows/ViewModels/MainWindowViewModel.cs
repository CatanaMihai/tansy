using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Tansy.Windows.Configuration;
using Tansy.Windows.Contracts;
using Tansy.Windows.Infrastructure;
using Tansy.Windows.Core;
using Tansy.Windows.Models;
using Tansy.Windows.Services.Overlay;
using Tansy.Windows.Services.Tv;

namespace Tansy.Windows.ViewModels;

public sealed class MainWindowViewModel : INotifyPropertyChanged
{
    private readonly ConversationOrchestrator conversationOrchestrator;
    private readonly WindowsAppSettingsStore windowsAppSettingsStore;
    private readonly RuntimeConfiguration runtimeConfiguration;
    private string runtimeMode;
    private string editableWorkerBaseUrl;
    private string editableSubscriptionClaudeModel;
    private string editableSubscriptionCodexModel;
    private string editableOllamaBaseUrl;
    private string editableOllamaModel;
    private string editableWhisperExecutablePath;
    private string editableWhisperModelPath;
    private string editableWhisperLanguage;
    private string editableTtsProvider;
    private string editableLocalTtsVoiceName;
    private string editablePiperExecutablePath;
    private string editablePiperModelPath;
    private string editablePiperSpeakerId;
    private string editableKokoroFolderPath;
    private string editableKokoroVoiceName;
    private string editableVoiceSpeed;
    private string workerSettingsStatusText;
    private bool wakeWordEnabled;
    private string wakeWord;
    private const int MaximumMessageCount = 60;
    private readonly string activeWakeWord;
    private string savedSettingsFingerprint;
    private bool hasLiveExchangeEnded;

    public event PropertyChangedEventHandler? PropertyChanged;

    // ── Settings pass-through ─────────────────────────────────────────
    public string WorkerBaseUrl => conversationOrchestrator.ConfiguredWorkerBaseUrl;
    public string WorkerConfigSourceDescription => conversationOrchestrator.WorkerConfigSourceDescription;
    public string SettingsFilePath => windowsAppSettingsStore.SettingsFilePath;

    public string RuntimeMode
    {
        get => runtimeMode;
        set
        {
            runtimeMode = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsClaudeMode));
            OnPropertyChanged(nameof(IsCodexMode));
            OnPropertyChanged(nameof(IsWorkerMode));
            OnPropertyChanged(nameof(IsLocalMode));
            OnPropertyChanged(nameof(HasUnsavedSettings));
        }
    }
    public IReadOnlyList<SettingChoice> RuntimeModeChoices { get; } =
    [
        new(SubscriptionOptions.ClaudeRuntimeMode, "Claude subscription"),
        new(SubscriptionOptions.CodexRuntimeMode, "ChatGPT subscription"),
        new("local", "Local model (Ollama)"),
        new("worker", "API keys (Worker)")
    ];
    public IReadOnlyList<SettingChoice> ClaudeModelChoices { get; }
    public IReadOnlyList<SettingChoice> VoiceChoices { get; } =
    [
        new("", "Automatic"),
        new("kokoro", "Natural (Kokoro)"),
        new("piper", "Piper"),
        new("windows", "Windows voice"),
        new("worker", "ElevenLabs (Worker)")
    ];
    public IReadOnlyList<SettingChoice> KokoroVoiceChoices { get; } =
    [
        new("af_heart", "Heart, American woman"),
        new("am_michael", "Michael, American man"),
        new("bf_emma", "Emma, British woman"),
        new("bm_george", "George, British man"),
        new("bm_fable", "Fable, British man")
    ];
    public IReadOnlyList<SettingChoice> VoiceSpeedChoices { get; } =
    [
        new("0.85", "Slow"),
        new("0.95", "Relaxed"),
        new("1.05", "Normal"),
        new("1.2", "Fast")
    ];
    public bool IsClaudeMode => RuntimeMode == SubscriptionOptions.ClaudeRuntimeMode;
    public bool IsCodexMode => RuntimeMode == SubscriptionOptions.CodexRuntimeMode;
    public bool IsWorkerMode => RuntimeMode == "worker";
    public bool IsLocalMode => RuntimeMode == "local";
    public bool UsesKokoroVoice => EditableTtsProvider == "kokoro";
    public bool HasVoiceSpeed => EditableTtsProvider != "worker";
    public bool UsesPiperVoice => EditableTtsProvider == "piper";
    public bool UsesWindowsVoice => EditableTtsProvider is "" or "windows";

    public string EditableWorkerBaseUrl { get => editableWorkerBaseUrl; set { editableWorkerBaseUrl = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasUnsavedSettings)); } }
    public string EditableSubscriptionClaudeModel { get => editableSubscriptionClaudeModel; set { editableSubscriptionClaudeModel = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasUnsavedSettings)); } }
    public string EditableSubscriptionCodexModel { get => editableSubscriptionCodexModel; set { editableSubscriptionCodexModel = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasUnsavedSettings)); } }
    public string EditableOllamaBaseUrl { get => editableOllamaBaseUrl; set { editableOllamaBaseUrl = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasUnsavedSettings)); } }
    public string EditableOllamaModel { get => editableOllamaModel; set { editableOllamaModel = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasUnsavedSettings)); } }
    public string EditableWhisperExecutablePath { get => editableWhisperExecutablePath; set { editableWhisperExecutablePath = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasUnsavedSettings)); } }
    public string EditableWhisperModelPath { get => editableWhisperModelPath; set { editableWhisperModelPath = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasUnsavedSettings)); } }
    public string EditableWhisperLanguage { get => editableWhisperLanguage; set { editableWhisperLanguage = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasUnsavedSettings)); } }
    public string EditableTtsProvider { get => editableTtsProvider; set { editableTtsProvider = value; OnPropertyChanged(); OnPropertyChanged(nameof(UsesKokoroVoice)); OnPropertyChanged(nameof(HasVoiceSpeed)); OnPropertyChanged(nameof(UsesPiperVoice)); OnPropertyChanged(nameof(UsesWindowsVoice)); OnPropertyChanged(nameof(HasUnsavedSettings)); } }
    public string EditableLocalTtsVoiceName { get => editableLocalTtsVoiceName; set { editableLocalTtsVoiceName = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasUnsavedSettings)); } }
    public string EditablePiperExecutablePath { get => editablePiperExecutablePath; set { editablePiperExecutablePath = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasUnsavedSettings)); } }
    public string EditablePiperModelPath { get => editablePiperModelPath; set { editablePiperModelPath = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasUnsavedSettings)); } }
    public string EditablePiperSpeakerId { get => editablePiperSpeakerId; set { editablePiperSpeakerId = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasUnsavedSettings)); } }
    public string EditableKokoroFolderPath { get => editableKokoroFolderPath; set { editableKokoroFolderPath = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasUnsavedSettings)); } }
    public string EditableKokoroVoiceName { get => editableKokoroVoiceName; set { editableKokoroVoiceName = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasUnsavedSettings)); } }
    public string EditableVoiceSpeed { get => editableVoiceSpeed; set { editableVoiceSpeed = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasUnsavedSettings)); } }
    public string WorkerSettingsStatusText { get => workerSettingsStatusText; set { workerSettingsStatusText = value; OnPropertyChanged(); } }
    public bool WakeWordEnabled { get => wakeWordEnabled; set { wakeWordEnabled = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasUnsavedSettings)); } }
    public string WakeWord { get => wakeWord; set { wakeWord = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasUnsavedSettings)); } }

    // Settings that differ from what is saved. They take effect after a restart.
    public bool HasUnsavedSettings => Fingerprint(CollectSettings()) != savedSettingsFingerprint;

    // ── Status, in everyday words ─────────────────────────────────────
    public bool IsRunning => conversationOrchestrator.IsRunning;
    public string ListeningLabel => IsRunning ? "On" : "Paused";
    public bool IsBusy => conversationOrchestrator.VoiceState is not (CompanionVoiceState.Idle or CompanionVoiceState.Error or CompanionVoiceState.ConfirmationPending);

    public OverlayVisualState OrbState => conversationOrchestrator.VoiceState switch
    {
        CompanionVoiceState.Listening or CompanionVoiceState.ConfirmationPending => OverlayVisualState.Listening,
        CompanionVoiceState.Processing => OverlayVisualState.Processing,
        CompanionVoiceState.Responding => OverlayVisualState.Responding,
        CompanionVoiceState.Executing => OverlayVisualState.Executing,
        _ => IsRunning ? OverlayVisualState.Standby : OverlayVisualState.Hidden
    };

    public string FriendlyStatus => conversationOrchestrator.VoiceState switch
    {
        CompanionVoiceState.Listening => "Listening",
        CompanionVoiceState.Processing => "Thinking",
        CompanionVoiceState.Responding => "Speaking",
        CompanionVoiceState.Executing => "Working on it",
        CompanionVoiceState.ConfirmationPending => "Waiting for your OK",
        CompanionVoiceState.Error => "Something went wrong",
        _ => IsRunning ? "Ready when you are" : "Tansy is paused"
    };

    public string FriendlyStatusDetail => conversationOrchestrator.VoiceState switch
    {
        CompanionVoiceState.Listening => "Go ahead. I\u2019ll answer when you stop talking.",
        CompanionVoiceState.Processing => "Looking at your screen and your question.",
        CompanionVoiceState.Responding => "Hold Ctrl + Alt to interrupt.",
        CompanionVoiceState.Executing => "Doing it on your computer now.",
        CompanionVoiceState.ConfirmationPending => "Say yes or no, or use the buttons below.",
        CompanionVoiceState.Error => conversationOrchestrator.StatusHeadline,
        _ when !IsRunning => "Turn on Listening to use your voice. Typing works either way.",
        _ => activeWakeWord.Length > 0
            ? $"Say \u201c{char.ToUpperInvariant(activeWakeWord[0])}{activeWakeWord[1..]}\u201d, or hold Ctrl + Alt and talk."
            : "Hold Ctrl + Alt and talk."
    };

    // ── Conversation ──────────────────────────────────────────────────
    public ObservableCollection<ConversationMessage> Messages { get; } = [];

    // The request being worked on, until it joins the conversation above.
    public string LiveRequest => IsLiveExchangeVisible ? conversationOrchestrator.LastTranscript : "";
    public string LiveReply => IsLiveExchangeVisible ? conversationOrchestrator.StreamingResponseText : "";
    public bool HasLiveRequest => LiveRequest.Length > 0;
    public bool HasLiveReply => LiveReply.Length > 0;
    public bool IsThinking => HasLiveRequest && !HasLiveReply && !IsConfirmationPending;
    public bool IsConversationEmpty => Messages.Count == 0 && !HasLiveRequest;

    private bool IsLiveExchangeVisible => !hasLiveExchangeEnded && conversationOrchestrator.VoiceState is
        CompanionVoiceState.Processing or CompanionVoiceState.Responding or CompanionVoiceState.Executing or CompanionVoiceState.ConfirmationPending;

    private void AddExchange(string request, string reply)
    {
        RunOnUiThread(() =>
        {
            hasLiveExchangeEnded = true;
            Messages.Add(new ConversationMessage(request, IsFromUser: true));
            Messages.Add(new ConversationMessage(reply, IsFromUser: false));
            while (Messages.Count > MaximumMessageCount)
            {
                Messages.RemoveAt(0);
            }
            NotifyConversation();
        });
    }

    private void NotifyConversation()
    {
        OnPropertyChanged(nameof(LiveRequest));
        OnPropertyChanged(nameof(LiveReply));
        OnPropertyChanged(nameof(HasLiveRequest));
        OnPropertyChanged(nameof(HasLiveReply));
        OnPropertyChanged(nameof(IsThinking));
        OnPropertyChanged(nameof(IsConversationEmpty));
    }

    // ── Orchestrator state ────────────────────────────────────────────
    public string RuntimeCapabilitySummary => $"{conversationOrchestrator.RuntimeCapabilityProfile.RuntimeMode} / {conversationOrchestrator.RuntimeCapabilityProfile.QualitySummary}";
    public string AssistantConfidenceSummary => conversationOrchestrator.AssistantConfidenceSummary;
    public string TargetResolutionSummary => conversationOrchestrator.TargetResolutionSummary;
    public string CurrentGoalSummary => string.IsNullOrWhiteSpace(conversationOrchestrator.CurrentGoalSummary) ? "None" : conversationOrchestrator.CurrentGoalSummary;
    public string CurrentAppSummary => string.IsNullOrWhiteSpace(conversationOrchestrator.CurrentAppSummary) ? "None" : conversationOrchestrator.CurrentAppSummary;
    public string CurrentDocumentSummary => string.IsNullOrWhiteSpace(conversationOrchestrator.CurrentDocumentSummary) ? "None" : conversationOrchestrator.CurrentDocumentSummary;
    public string CurrentWebsiteSummary => string.IsNullOrWhiteSpace(conversationOrchestrator.CurrentWebsiteSummary) ? "None" : conversationOrchestrator.CurrentWebsiteSummary;
    public string LastActionSummary => string.IsNullOrWhiteSpace(conversationOrchestrator.LastActionSummary) ? "None" : conversationOrchestrator.LastActionSummary;
    public string CurrentTargetAppDetail => string.IsNullOrWhiteSpace(conversationOrchestrator.CurrentTargetAppSummary) ? "None" : conversationOrchestrator.CurrentTargetAppSummary;
    public string CurrentAppWorkflowDetail => string.IsNullOrWhiteSpace(conversationOrchestrator.CurrentAppWorkflowSummary) ? "None" : conversationOrchestrator.CurrentAppWorkflowSummary;
    public string CurrentUiTargetDetail => string.IsNullOrWhiteSpace(conversationOrchestrator.CurrentUiTargetSummary) ? "None" : conversationOrchestrator.CurrentUiTargetSummary;
    public string LatencyStatusSummary => conversationOrchestrator.LatencyStatusSummary;
    public string CloudPlannerModeSummary => conversationOrchestrator.CloudPlannerModeSummary;
    public string LastVerificationSummary => conversationOrchestrator.LastVerificationSummary;
    public string TokenSavingModeSummary => conversationOrchestrator.TokenSavingModeSummary;
    public string ContextWindowModeSummary => conversationOrchestrator.ContextWindowModeSummary;
    public string ActiveTaskContextSummary => conversationOrchestrator.ActiveTaskContextSummary;
    public string ContextReuseSummary => conversationOrchestrator.ContextReuseSummary;
    public string LongTermMemorySummary => conversationOrchestrator.LongTermMemorySummary;
    public string MicrophoneStatusText => conversationOrchestrator.PermissionSnapshot.MicrophoneStatusText;
    public string ScreenCaptureStatusText => conversationOrchestrator.PermissionSnapshot.ScreenCaptureStatusText;
    public string GlobalShortcutStatusText => conversationOrchestrator.PermissionSnapshot.GlobalShortcutStatusText;
    public bool HasMicrophoneAccess => conversationOrchestrator.PermissionSnapshot.HasMicrophoneAccess;
    public bool HasScreenCaptureAccess => conversationOrchestrator.PermissionSnapshot.HasScreenCaptureAccess;
    public bool HasGlobalShortcutAccess => conversationOrchestrator.PermissionSnapshot.HasGlobalShortcutAccess;
    public IReadOnlyList<string> RememberedFacts => conversationOrchestrator.RememberedFacts;
    public bool HasRememberedFacts => RememberedFacts.Count > 0;

    // ── Confirmation panel ────────────────────────────────────────────
    public bool IsConfirmationPending => conversationOrchestrator.VoiceState == CompanionVoiceState.ConfirmationPending;

    public string ConfirmationQuestion =>
        conversationOrchestrator.PendingConfirmation is { Reason.Length: > 0 } confirmation ? confirmation.Reason : "Is it OK to go ahead?";

    public string ConfirmationDescription =>
        conversationOrchestrator.PendingConfirmation is { } confirmation
            ? $"{confirmation.ActionSummary.Replace("_", " ")} \u2192 {confirmation.TargetDescription}"
            : "";

    // ── Notes and appearance ──────────────────────────────────────────
    public NotesViewModel Notes { get; }
    public UiPreferences Preferences { get; }

    public string Appearance
    {
        get => Preferences.Appearance;
        set { Preferences.Appearance = value; Preferences.Save(); OnPropertyChanged(); }
    }

    public bool StartsListeningOnLaunch
    {
        get => Preferences.StartsListeningOnLaunch;
        set { Preferences.StartsListeningOnLaunch = value; Preferences.Save(); OnPropertyChanged(); }
    }

    // ── Task queue ────────────────────────────────────────────────────
    public ObservableCollection<string> QueuedTaskSummaries { get; } = [];

    public bool HasQueuedTasks => QueuedTaskSummaries.Count > 0;

    private void SyncQueuedTasks()
    {
        System.Windows.Application.Current.Dispatcher.Invoke(() =>
        {
            QueuedTaskSummaries.Clear();
            foreach (string label in conversationOrchestrator.QueuedInputLabels)
            {
                QueuedTaskSummaries.Add(label);
            }
            OnPropertyChanged(nameof(HasQueuedTasks));
        });
    }

    // ── Typed input ───────────────────────────────────────────────────
    private string typedInput = "";
    public string TypedInput
    {
        get => typedInput;
        set { typedInput = value; OnPropertyChanged(); }
    }

    public async Task SubmitTypedInputAsync()
    {
        string text = TypedInput.Trim();
        TypedInput = "";
        if (!string.IsNullOrWhiteSpace(text))
        {
            await conversationOrchestrator.SubmitTypedInputAsync(text);
        }
    }

    // ── Lights ────────────────────────────────────────────────────────
    private readonly ILightService lightService;
    private string lightsProblem = "";
    private bool isCheckingLights;

    public bool HasLightsConnected => lightService.IsConnected;
    public bool HasNoLightsConnected => !lightService.IsConnected;
    public bool CanCheckLights => !isCheckingLights;
    public string LightsProblem => lightsProblem;
    public bool HasLightsProblem => lightsProblem.Length > 0;
    public string LightsStatus => isCheckingLights
        ? "Checking..."
        : !lightService.IsConnected
            ? "Paste your Govee API key"
            : lightService.LightNames is { Count: > 0 } names ? string.Join(", ", names) : "Connected, but no lights found yet";

    // Returns whether the key works.
    public Task<bool> ConnectLightsAsync(string apiKey) => CheckLightsAsync(() => lightService.ConnectAsync(apiKey, CancellationToken.None));

    public Task<bool> RefreshLightsAsync() => CheckLightsAsync(() => lightService.RefreshAsync(CancellationToken.None));

    public void DisconnectLights()
    {
        lightsProblem = "";
        lightService.Disconnect();
    }

    private async Task<bool> CheckLightsAsync(Func<Task> check)
    {
        isCheckingLights = true;
        lightsProblem = "";
        NotifyLights();
        try
        {
            await check();
        }
        catch (LightException exception)
        {
            lightsProblem = exception.Message;
        }
        finally
        {
            isCheckingLights = false;
            NotifyLights();
        }

        return lightsProblem.Length == 0;
    }

    private void NotifyLights()
    {
        OnPropertyChanged(nameof(HasLightsConnected));
        OnPropertyChanged(nameof(HasNoLightsConnected));
        OnPropertyChanged(nameof(CanCheckLights));
        OnPropertyChanged(nameof(LightsProblem));
        OnPropertyChanged(nameof(HasLightsProblem));
        OnPropertyChanged(nameof(LightsStatus));
    }

    // ── TV ────────────────────────────────────────────────────────────
    private readonly ITvService tvService;
    private string tvProblem = "";
    private bool isConnectingTv;

    public bool HasTvConnected => tvService.IsConnected;
    public bool HasNoTvConnected => !tvService.IsConnected;
    public bool CanConnectTv => !isConnectingTv;
    public string TvProblem => tvProblem;
    public bool HasTvProblem => tvProblem.Length > 0;
    public string TvStatus => isConnectingTv
        ? "Accept the message on your TV"
        : tvService.IsConnected ? tvService.TvName : "Turn the TV on first";

    public bool HasTvHome => tvService.HasHome;
    public bool OpensTvHome
    {
        get => Preferences.OpensTvHome;
        set { Preferences.OpensTvHome = value; Preferences.Save(); }
    }
    public string TvHomeRenewal => Preferences.TvHomeRenewedOn is { } renewedOn
        ? $"Press EXTEND in Developer Mode on the TV before about {renewedOn + TvHomeWatcher.LifetimeAfterRenewal:d MMMM}"
        : "Press EXTEND in Developer Mode on the TV every month";

    public void MarkTvHomeRenewed() => tvService.MarkHomeRenewed();

    public async Task ConnectTvAsync()
    {
        isConnectingTv = true;
        tvProblem = "";
        NotifyTv();
        try
        {
            await tvService.ConnectAsync(CancellationToken.None);
        }
        catch (TvException exception)
        {
            tvProblem = exception.Message;
        }
        catch (Exception exception)
        {
            TansyWindowsLogger.LogException("MainWindowViewModel.ConnectTvAsync", exception);
            tvProblem = "Something went wrong while connecting the TV. Try again.";
        }
        finally
        {
            isConnectingTv = false;
            NotifyTv();
        }
    }

    public void DisconnectTv()
    {
        tvProblem = "";
        tvService.Disconnect();
    }

    private void NotifyTv()
    {
        OnPropertyChanged(nameof(HasTvConnected));
        OnPropertyChanged(nameof(HasNoTvConnected));
        OnPropertyChanged(nameof(CanConnectTv));
        OnPropertyChanged(nameof(TvProblem));
        OnPropertyChanged(nameof(HasTvProblem));
        OnPropertyChanged(nameof(TvStatus));
        OnPropertyChanged(nameof(HasTvHome));
        OnPropertyChanged(nameof(OpensTvHome));
        OnPropertyChanged(nameof(TvHomeRenewal));
    }

    // ── Activity log ──────────────────────────────────────────────────
    public ObservableCollection<ActivityLogEntry> ActivityLog { get; } = [];
    public ObservableCollection<string> ExecutionTraceEntries { get; } = [];

    // ── Constructor ───────────────────────────────────────────────────
    public MainWindowViewModel(
        ConversationOrchestrator initializedConversationOrchestrator,
        RuntimeConfiguration initializedRuntimeConfiguration,
        WindowsAppSettingsStore initializedWindowsAppSettingsStore,
        NotesViewModel initializedNotes,
        UiPreferences initializedPreferences,
        ILightService initializedLightService,
        ITvService initializedTvService)
    {
        Notes = initializedNotes;
        Preferences = initializedPreferences;
        lightService = initializedLightService;
        lightService.Changed += (_, _) => RunOnUiThread(NotifyLights);
        tvService = initializedTvService;
        tvService.Changed += (_, _) => RunOnUiThread(NotifyTv);
        Preferences.Changed += () => RunOnUiThread(NotifyTv);
        conversationOrchestrator = initializedConversationOrchestrator;
        runtimeConfiguration = initializedRuntimeConfiguration;
        windowsAppSettingsStore = initializedWindowsAppSettingsStore;

        runtimeMode = initializedRuntimeConfiguration.RuntimeMode;
        editableWorkerBaseUrl = initializedRuntimeConfiguration.WorkerProxyOptions.BaseUrl;
        editableSubscriptionClaudeModel = initializedRuntimeConfiguration.SubscriptionOptions.ClaudeModel;
        editableSubscriptionCodexModel = initializedRuntimeConfiguration.SubscriptionOptions.CodexModel;
        editableOllamaBaseUrl = initializedRuntimeConfiguration.LocalRuntimeOptions.OllamaBaseUrl;
        editableOllamaModel = initializedRuntimeConfiguration.LocalRuntimeOptions.OllamaModel;
        editableWhisperExecutablePath = initializedRuntimeConfiguration.LocalRuntimeOptions.WhisperExecutablePath;
        editableWhisperModelPath = initializedRuntimeConfiguration.LocalRuntimeOptions.WhisperModelPath;
        editableWhisperLanguage = initializedRuntimeConfiguration.LocalRuntimeOptions.WhisperLanguage;
        editableTtsProvider = initializedRuntimeConfiguration.LocalRuntimeOptions.TtsProvider;
        editableLocalTtsVoiceName = initializedRuntimeConfiguration.LocalRuntimeOptions.LocalTtsVoiceName;
        editablePiperExecutablePath = initializedRuntimeConfiguration.LocalRuntimeOptions.PiperExecutablePath;
        editablePiperModelPath = initializedRuntimeConfiguration.LocalRuntimeOptions.PiperModelPath;
        editablePiperSpeakerId = initializedRuntimeConfiguration.LocalRuntimeOptions.PiperSpeakerId?.ToString() ?? "";
        editableKokoroFolderPath = initializedRuntimeConfiguration.LocalRuntimeOptions.KokoroFolderPath;
        editableKokoroVoiceName = initializedRuntimeConfiguration.LocalRuntimeOptions.KokoroVoiceName;
        editableVoiceSpeed = initializedRuntimeConfiguration.LocalRuntimeOptions.VoiceSpeed.ToString(System.Globalization.CultureInfo.InvariantCulture);
        wakeWordEnabled = initializedRuntimeConfiguration.InteractionOptions.WakeWordEnabled;
        wakeWord = initializedRuntimeConfiguration.InteractionOptions.WakeWord;
        workerSettingsStatusText = "";
        activeWakeWord = wakeWordEnabled ? wakeWord.Trim() : "";

        List<SettingChoice> claudeModels =
        [
            new("opus", "Opus, the smartest"),
            new("sonnet", "Sonnet, lighter on your plan"),
            new("haiku", "Haiku, the quickest")
        ];
        if (claudeModels.All(choice => choice.Value != editableSubscriptionClaudeModel))
        {
            claudeModels.Add(new SettingChoice(editableSubscriptionClaudeModel, editableSubscriptionClaudeModel));
        }
        ClaudeModelChoices = claudeModels;
        savedSettingsFingerprint = Fingerprint(CollectSettings());

        conversationOrchestrator.StateChanged += (_, _) => RunOnUiThread(() =>
        {
            if (conversationOrchestrator.VoiceState is CompanionVoiceState.Idle or CompanionVoiceState.Listening)
            {
                hasLiveExchangeEnded = false;
            }
            SyncExecutionTrace();
            NotifyAllOrchestratorProperties();
        });
        conversationOrchestrator.ExchangeCompleted += AddExchange;

        conversationOrchestrator.QueueChanged += (_, _) => SyncQueuedTasks();

        conversationOrchestrator.ActivityLogged += (_, entry) =>
        {
            ActivityLog.Insert(0, entry);
            if (ActivityLog.Count > 50)
            {
                ActivityLog.RemoveAt(ActivityLog.Count - 1);
            }
        };

        SyncExecutionTrace();
    }

    public bool SaveSettings()
    {
        string trimmedWorkerBaseUrl = EditableWorkerBaseUrl.Trim();
        string trimmedRuntimeMode = RuntimeMode.Trim().ToLowerInvariant();

        if (!RuntimeModeChoices.Any(choice => choice.Value == trimmedRuntimeMode))
        {
            WorkerSettingsStatusText = "Runtime mode must be 'claude', 'codex', 'worker' or 'local'.";
            return false;
        }

        if (trimmedRuntimeMode == "worker" && string.IsNullOrWhiteSpace(trimmedWorkerBaseUrl))
        {
            WorkerSettingsStatusText = "Worker URL cannot be empty.";
            return false;
        }

        if (trimmedRuntimeMode == "worker"
            && (!Uri.TryCreate(trimmedWorkerBaseUrl, UriKind.Absolute, out Uri? uri)
                || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)))
        {
            WorkerSettingsStatusText = "Worker URL must be a valid http/https address.";
            return false;
        }

        string trimmedTtsProvider = EditableTtsProvider.Trim().ToLowerInvariant();
        if (trimmedTtsProvider.Length > 0 && trimmedTtsProvider is not ("worker" or "windows" or "piper" or "kokoro"))
        {
            WorkerSettingsStatusText = "Choose one of the voices in the list.";
            return false;
        }

        if (EditablePiperSpeakerId.Trim().Length > 0 && !int.TryParse(EditablePiperSpeakerId.Trim(), out _))
        {
            WorkerSettingsStatusText = "Piper speaker must be a whole number.";
            return false;
        }

        WindowsAppSettings settings = CollectSettings();
        windowsAppSettingsStore.Save(settings);
        savedSettingsFingerprint = Fingerprint(settings);
        WorkerSettingsStatusText = "";
        OnPropertyChanged(nameof(HasUnsavedSettings));
        return true;
    }

    private WindowsAppSettings CollectSettings()
    {
        // Settings without a control here keep the value they had.
        WindowsAppSettings savedSettings = windowsAppSettingsStore.Load();
        return new WindowsAppSettings
        {
            RuntimeMode = RuntimeMode.Trim().ToLowerInvariant(),
            WorkerBaseUrl = EditableWorkerBaseUrl.Trim(),
            SubscriptionClaudeModel = EditableSubscriptionClaudeModel.Trim(),
            SubscriptionCodexModel = EditableSubscriptionCodexModel.Trim(),
            OllamaBaseUrl = EditableOllamaBaseUrl.Trim(),
            OllamaModel = EditableOllamaModel.Trim(),
            WhisperExecutablePath = EditableWhisperExecutablePath.Trim(),
            WhisperModelPath = EditableWhisperModelPath.Trim(),
            WhisperLanguage = string.IsNullOrWhiteSpace(EditableWhisperLanguage) ? "en" : EditableWhisperLanguage.Trim(),
            TtsProvider = EditableTtsProvider.Trim().ToLowerInvariant(),
            LocalTtsVoiceName = EditableLocalTtsVoiceName.Trim(),
            PiperExecutablePath = EditablePiperExecutablePath.Trim(),
            PiperModelPath = EditablePiperModelPath.Trim(),
            PiperSpeakerId = int.TryParse(EditablePiperSpeakerId.Trim(), out int speakerId) ? speakerId : null,
            KokoroFolderPath = EditableKokoroFolderPath.Trim(),
            KokoroVoiceName = EditableKokoroVoiceName,
            // A speed set by hand in the file is not in the list, so the box is empty and it is kept.
            VoiceSpeed = double.TryParse(EditableVoiceSpeed, System.Globalization.CultureInfo.InvariantCulture, out double voiceSpeed) ? voiceSpeed : savedSettings.VoiceSpeed,
            LifeTrackerApiUrl = savedSettings.LifeTrackerApiUrl,
            WakeWordEnabled = WakeWordEnabled,
            WakeWord = string.IsNullOrWhiteSpace(WakeWord) ? "tansy" : WakeWord.Trim().ToLowerInvariant()
        };
    }

    private static string Fingerprint(WindowsAppSettings settings) => System.Text.Json.JsonSerializer.Serialize(settings);

    private void NotifyAllOrchestratorProperties()
    {
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(ListeningLabel));
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(OrbState));
        OnPropertyChanged(nameof(FriendlyStatus));
        OnPropertyChanged(nameof(FriendlyStatusDetail));
        OnPropertyChanged(nameof(HasMicrophoneAccess));
        OnPropertyChanged(nameof(HasScreenCaptureAccess));
        OnPropertyChanged(nameof(HasGlobalShortcutAccess));
        OnPropertyChanged(nameof(RememberedFacts));
        OnPropertyChanged(nameof(HasRememberedFacts));
        NotifyConversation();
        OnPropertyChanged(nameof(RuntimeCapabilitySummary));
        OnPropertyChanged(nameof(AssistantConfidenceSummary));
        OnPropertyChanged(nameof(TargetResolutionSummary));
        OnPropertyChanged(nameof(CurrentGoalSummary));
        OnPropertyChanged(nameof(CurrentAppSummary));
        OnPropertyChanged(nameof(CurrentDocumentSummary));
        OnPropertyChanged(nameof(CurrentWebsiteSummary));
        OnPropertyChanged(nameof(LastActionSummary));
        OnPropertyChanged(nameof(CurrentTargetAppDetail));
        OnPropertyChanged(nameof(CurrentAppWorkflowDetail));
        OnPropertyChanged(nameof(CurrentUiTargetDetail));
        OnPropertyChanged(nameof(LatencyStatusSummary));
        OnPropertyChanged(nameof(CloudPlannerModeSummary));
        OnPropertyChanged(nameof(LastVerificationSummary));
        OnPropertyChanged(nameof(TokenSavingModeSummary));
        OnPropertyChanged(nameof(ContextWindowModeSummary));
        OnPropertyChanged(nameof(ActiveTaskContextSummary));
        OnPropertyChanged(nameof(ContextReuseSummary));
        OnPropertyChanged(nameof(LongTermMemorySummary));
        OnPropertyChanged(nameof(MicrophoneStatusText));
        OnPropertyChanged(nameof(ScreenCaptureStatusText));
        OnPropertyChanged(nameof(GlobalShortcutStatusText));
        OnPropertyChanged(nameof(IsConfirmationPending));
        OnPropertyChanged(nameof(ConfirmationQuestion));
        OnPropertyChanged(nameof(ConfirmationDescription));
        OnPropertyChanged(nameof(WorkerBaseUrl));
        OnPropertyChanged(nameof(WorkerConfigSourceDescription));
    }

    private void SyncExecutionTrace()
    {
        ExecutionTraceEntries.Clear();
        foreach (string executionTraceEntry in conversationOrchestrator.ExecutionTrace)
        {
            ExecutionTraceEntries.Add(executionTraceEntry);
        }
    }

    private static void RunOnUiThread(Action action)
    {
        System.Windows.Threading.Dispatcher? dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            dispatcher.InvokeAsync(action);
        }
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public sealed record SettingChoice(string Value, string Label);

public sealed record ConversationMessage(string Text, bool IsFromUser);
