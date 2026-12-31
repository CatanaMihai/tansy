using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using WpfColor = System.Windows.Media.Color;
using WpfBrush = System.Windows.Media.Brush;
using WpfSolidColorBrush = System.Windows.Media.SolidColorBrush;
using Clicky.Windows.Configuration;
using Clicky.Windows.Core;
using Clicky.Windows.Models;
using Clicky.Windows.Models.Assistant;

namespace Clicky.Windows.ViewModels;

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
    private string workerSettingsStatusText;
    private bool wakeWordEnabled;
    private string wakeWord;
    private bool continuousConversationEnabled;

    public event PropertyChangedEventHandler? PropertyChanged;

    // ── Settings pass-through ─────────────────────────────────────────
    public string WorkerBaseUrl => conversationOrchestrator.ConfiguredWorkerBaseUrl;
    public string WorkerConfigSourceDescription => conversationOrchestrator.WorkerConfigSourceDescription;
    public string SettingsFilePath => windowsAppSettingsStore.SettingsFilePath;

    public string RuntimeMode
    {
        get => runtimeMode;
        set { runtimeMode = value; OnPropertyChanged(); OnPropertyChanged(nameof(IsWorkerMode)); OnPropertyChanged(nameof(IsLocalMode)); }
    }
    public IReadOnlyList<string> AvailableRuntimeModes { get; } = [SubscriptionOptions.ClaudeRuntimeMode, SubscriptionOptions.CodexRuntimeMode, "worker", "local"];
    public bool IsWorkerMode => RuntimeMode == "worker";
    public bool IsLocalMode => RuntimeMode == "local";

    public string EditableWorkerBaseUrl { get => editableWorkerBaseUrl; set { editableWorkerBaseUrl = value; OnPropertyChanged(); } }
    public string EditableSubscriptionClaudeModel { get => editableSubscriptionClaudeModel; set { editableSubscriptionClaudeModel = value; OnPropertyChanged(); } }
    public string EditableSubscriptionCodexModel { get => editableSubscriptionCodexModel; set { editableSubscriptionCodexModel = value; OnPropertyChanged(); } }
    public string EditableOllamaBaseUrl { get => editableOllamaBaseUrl; set { editableOllamaBaseUrl = value; OnPropertyChanged(); } }
    public string EditableOllamaModel { get => editableOllamaModel; set { editableOllamaModel = value; OnPropertyChanged(); } }
    public string EditableWhisperExecutablePath { get => editableWhisperExecutablePath; set { editableWhisperExecutablePath = value; OnPropertyChanged(); } }
    public string EditableWhisperModelPath { get => editableWhisperModelPath; set { editableWhisperModelPath = value; OnPropertyChanged(); } }
    public string EditableWhisperLanguage { get => editableWhisperLanguage; set { editableWhisperLanguage = value; OnPropertyChanged(); } }
    public string EditableTtsProvider { get => editableTtsProvider; set { editableTtsProvider = value; OnPropertyChanged(); } }
    public string EditableLocalTtsVoiceName { get => editableLocalTtsVoiceName; set { editableLocalTtsVoiceName = value; OnPropertyChanged(); } }
    public string EditablePiperExecutablePath { get => editablePiperExecutablePath; set { editablePiperExecutablePath = value; OnPropertyChanged(); } }
    public string EditablePiperModelPath { get => editablePiperModelPath; set { editablePiperModelPath = value; OnPropertyChanged(); } }
    public string EditablePiperSpeakerId { get => editablePiperSpeakerId; set { editablePiperSpeakerId = value; OnPropertyChanged(); } }
    public string WorkerSettingsStatusText { get => workerSettingsStatusText; set { workerSettingsStatusText = value; OnPropertyChanged(); } }
    public bool WakeWordEnabled { get => wakeWordEnabled; set { wakeWordEnabled = value; OnPropertyChanged(); } }
    public string WakeWord { get => wakeWord; set { wakeWord = value; OnPropertyChanged(); } }
    public bool ContinuousConversationEnabled { get => continuousConversationEnabled; set { continuousConversationEnabled = value; OnPropertyChanged(); } }

    // ── Orchestrator state ────────────────────────────────────────────
    public string VoiceStateLabel => conversationOrchestrator.VoiceState switch
    {
        CompanionVoiceState.Idle => "Ready",
        CompanionVoiceState.Listening => "Listening",
        CompanionVoiceState.Processing => "Processing",
        CompanionVoiceState.Responding => "Responding",
        CompanionVoiceState.ConfirmationPending => "Awaiting Confirmation",
        CompanionVoiceState.Executing => "Executing",
        CompanionVoiceState.Error => "Error",
        _ => conversationOrchestrator.VoiceState.ToString()
    };

    public string LastTranscript => conversationOrchestrator.LastTranscript;
    public string StreamingResponseText => conversationOrchestrator.StreamingResponseText;
    public string StatusHeadline => conversationOrchestrator.StatusHeadline;
    public string StatusDetail => conversationOrchestrator.StatusDetail;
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
    public bool NeedsSetup => !conversationOrchestrator.PermissionSnapshot.IsReady;
    public string StartButtonLabel => conversationOrchestrator.PermissionSnapshot.IsReady ? "Start" : "Check & Start";

    // ── State indicator color ─────────────────────────────────────────
    public WpfBrush StateIndicatorBrush => conversationOrchestrator.VoiceState switch
    {
        CompanionVoiceState.Listening          => new WpfSolidColorBrush(WpfColor.FromRgb(63,  185, 80)),
        CompanionVoiceState.Processing         => new WpfSolidColorBrush(WpfColor.FromRgb(210, 153, 34)),
        CompanionVoiceState.Responding         => new WpfSolidColorBrush(WpfColor.FromRgb(56,  139, 253)),
        CompanionVoiceState.ConfirmationPending=> new WpfSolidColorBrush(WpfColor.FromRgb(240, 136, 62)),
        CompanionVoiceState.Executing          => new WpfSolidColorBrush(WpfColor.FromRgb(188, 140, 255)),
        CompanionVoiceState.Error              => new WpfSolidColorBrush(WpfColor.FromRgb(248, 81,  73)),
        _                                      => new WpfSolidColorBrush(WpfColor.FromRgb(48,  54,  61))
    };

    // ── Readiness dot colors ──────────────────────────────────────────
    public WpfBrush MicStatusColor => conversationOrchestrator.PermissionSnapshot.HasMicrophoneAccess
        ? new WpfSolidColorBrush(WpfColor.FromRgb(63, 185, 80))
        : new WpfSolidColorBrush(WpfColor.FromRgb(248, 81, 73));
    public WpfBrush ScreenStatusColor => conversationOrchestrator.PermissionSnapshot.HasScreenCaptureAccess
        ? new WpfSolidColorBrush(WpfColor.FromRgb(63, 185, 80))
        : new WpfSolidColorBrush(WpfColor.FromRgb(248, 81, 73));
    public WpfBrush ShortcutStatusColor => conversationOrchestrator.PermissionSnapshot.HasGlobalShortcutAccess
        ? new WpfSolidColorBrush(WpfColor.FromRgb(63, 185, 80))
        : new WpfSolidColorBrush(WpfColor.FromRgb(248, 81, 73));

    // ── Confirmation panel ────────────────────────────────────────────
    public Visibility ConfirmationPanelVisibility =>
        conversationOrchestrator.VoiceState == CompanionVoiceState.ConfirmationPending
            ? Visibility.Visible
            : Visibility.Collapsed;

    public string ConfirmationDescription =>
        conversationOrchestrator.PendingConfirmation is { } c
            ? $"{c.ActionSummary.Replace("_", " ")} → {c.TargetDescription}"
            : "";

    public string ConfirmationReason =>
        conversationOrchestrator.PendingConfirmation?.Reason ?? "";

    // ── Tab navigation ────────────────────────────────────────────────
    private string activeTab = "Home";

    public string ActiveTab
    {
        get => activeTab;
        set { activeTab = value; OnPropertyChanged(); OnPropertyChanged(nameof(HomeTabVisibility)); OnPropertyChanged(nameof(NotesTabVisibility)); OnPropertyChanged(nameof(SettingsTabVisibility)); }
    }

    public Visibility HomeTabVisibility => activeTab == "Home" ? Visibility.Visible : Visibility.Collapsed;
    public Visibility NotesTabVisibility => activeTab == "Notes" ? Visibility.Visible : Visibility.Collapsed;
    public Visibility SettingsTabVisibility => activeTab == "Settings" ? Visibility.Visible : Visibility.Collapsed;

    // ── Saved notes ───────────────────────────────────────────────────
    public ObservableCollection<SavedNote> SavedNotes { get; } = [];

    public Visibility EmptyNotesVisibility => SavedNotes.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    public void AddNote(string title, string content)
    {
        System.Windows.Application.Current.Dispatcher.Invoke(() =>
        {
            SavedNotes.Insert(0, new SavedNote { Title = title, Content = content });
            OnPropertyChanged(nameof(EmptyNotesVisibility));
        });
    }

    public void DeleteNote(string id)
    {
        SavedNote? note = SavedNotes.FirstOrDefault(n => n.Id == id);
        if (note is not null)
        {
            SavedNotes.Remove(note);
            OnPropertyChanged(nameof(EmptyNotesVisibility));
        }
    }

    // ── Task queue ────────────────────────────────────────────────────
    public ObservableCollection<string> QueuedTaskSummaries { get; } = [];

    public Visibility QueueVisibility => QueuedTaskSummaries.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    private void SyncQueuedTasks()
    {
        System.Windows.Application.Current.Dispatcher.Invoke(() =>
        {
            QueuedTaskSummaries.Clear();
            foreach (string label in conversationOrchestrator.QueuedInputLabels)
            {
                QueuedTaskSummaries.Add(label);
            }
            OnPropertyChanged(nameof(QueueVisibility));
        });
    }

    // ── Typed input ───────────────────────────────────────────────────
    private string typedInput = "";
    private bool isTypedInputVisible;

    public string TypedInput
    {
        get => typedInput;
        set { typedInput = value; OnPropertyChanged(); }
    }

    public bool IsTypedInputVisible
    {
        get => isTypedInputVisible;
        set { isTypedInputVisible = value; OnPropertyChanged(); OnPropertyChanged(nameof(TypedInputVisibility)); }
    }

    public Visibility TypedInputVisibility => isTypedInputVisible ? Visibility.Visible : Visibility.Collapsed;

    public async Task SubmitTypedInputAsync()
    {
        string text = TypedInput.Trim();
        TypedInput = "";
        if (!string.IsNullOrWhiteSpace(text))
        {
            await conversationOrchestrator.SubmitTypedInputAsync(text);
        }
    }

    // ── Activity log ──────────────────────────────────────────────────
    public ObservableCollection<ActivityLogEntry> ActivityLog { get; } = [];
    public ObservableCollection<string> ExecutionTraceEntries { get; } = [];

    public Visibility EmptyLogVisibility =>
        ActivityLog.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility EmptyExecutionTraceVisibility =>
        ExecutionTraceEntries.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

    // ── Constructor ───────────────────────────────────────────────────
    public MainWindowViewModel(
        ConversationOrchestrator initializedConversationOrchestrator,
        RuntimeConfiguration initializedRuntimeConfiguration,
        WindowsAppSettingsStore initializedWindowsAppSettingsStore)
    {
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
        wakeWordEnabled = initializedRuntimeConfiguration.InteractionOptions.WakeWordEnabled;
        wakeWord = initializedRuntimeConfiguration.InteractionOptions.WakeWord;
        continuousConversationEnabled = initializedRuntimeConfiguration.InteractionOptions.ContinuousConversationEnabled;
        workerSettingsStatusText = $"Source: {initializedConversationOrchestrator.WorkerConfigSourceDescription}";

        conversationOrchestrator.StateChanged += (_, _) =>
        {
            SyncExecutionTrace();
            NotifyAllOrchestratorProperties();
        };

        conversationOrchestrator.QueueChanged += (_, _) => SyncQueuedTasks();

        conversationOrchestrator.ActivityLogged += (_, entry) =>
        {
            ActivityLog.Insert(0, entry);
            if (ActivityLog.Count > 50)
            {
                ActivityLog.RemoveAt(ActivityLog.Count - 1);
            }
            OnPropertyChanged(nameof(EmptyLogVisibility));
        };

        SyncExecutionTrace();
    }

    public bool SaveSettings()
    {
        string trimmedWorkerBaseUrl = EditableWorkerBaseUrl.Trim();
        string trimmedRuntimeMode = RuntimeMode.Trim().ToLowerInvariant();

        if (!AvailableRuntimeModes.Contains(trimmedRuntimeMode))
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
        if (trimmedTtsProvider.Length > 0 && trimmedTtsProvider is not ("worker" or "windows" or "piper"))
        {
            WorkerSettingsStatusText = "TTS provider must be blank, 'worker', 'windows', or 'piper'.";
            return false;
        }

        int? parsedPiperSpeakerId = null;
        string trimmedPiperSpeakerId = EditablePiperSpeakerId.Trim();
        if (!string.IsNullOrWhiteSpace(trimmedPiperSpeakerId))
        {
            if (!int.TryParse(trimmedPiperSpeakerId, out int speakerId))
            {
                WorkerSettingsStatusText = "Piper speaker id must be a whole number.";
                return false;
            }

            parsedPiperSpeakerId = speakerId;
        }

        windowsAppSettingsStore.Save(new WindowsAppSettings
        {
            RuntimeMode = trimmedRuntimeMode,
            WorkerBaseUrl = trimmedWorkerBaseUrl,
            SubscriptionClaudeModel = EditableSubscriptionClaudeModel.Trim(),
            SubscriptionCodexModel = EditableSubscriptionCodexModel.Trim(),
            OllamaBaseUrl = EditableOllamaBaseUrl.Trim(),
            OllamaModel = EditableOllamaModel.Trim(),
            WhisperExecutablePath = EditableWhisperExecutablePath.Trim(),
            WhisperModelPath = EditableWhisperModelPath.Trim(),
            WhisperLanguage = string.IsNullOrWhiteSpace(EditableWhisperLanguage) ? "en" : EditableWhisperLanguage.Trim(),
            TtsProvider = trimmedTtsProvider,
            LocalTtsVoiceName = EditableLocalTtsVoiceName.Trim(),
            PiperExecutablePath = EditablePiperExecutablePath.Trim(),
            PiperModelPath = EditablePiperModelPath.Trim(),
            PiperSpeakerId = parsedPiperSpeakerId,
            WakeWordEnabled = WakeWordEnabled,
            WakeWord = string.IsNullOrWhiteSpace(WakeWord) ? "clicky" : WakeWord.Trim().ToLowerInvariant(),
            ContinuousConversationEnabled = ContinuousConversationEnabled
        });

        WorkerSettingsStatusText = "Saved. Restart Clicky for changes to take effect.";
        return true;
    }

    private void NotifyAllOrchestratorProperties()
    {
        OnPropertyChanged(nameof(VoiceStateLabel));
        OnPropertyChanged(nameof(LastTranscript));
        OnPropertyChanged(nameof(StreamingResponseText));
        OnPropertyChanged(nameof(StatusHeadline));
        OnPropertyChanged(nameof(StatusDetail));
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
        OnPropertyChanged(nameof(NeedsSetup));
        OnPropertyChanged(nameof(StartButtonLabel));
        OnPropertyChanged(nameof(StateIndicatorBrush));
        OnPropertyChanged(nameof(MicStatusColor));
        OnPropertyChanged(nameof(ScreenStatusColor));
        OnPropertyChanged(nameof(ShortcutStatusColor));
        OnPropertyChanged(nameof(ConfirmationPanelVisibility));
        OnPropertyChanged(nameof(ConfirmationDescription));
        OnPropertyChanged(nameof(ConfirmationReason));
        OnPropertyChanged(nameof(WorkerBaseUrl));
        OnPropertyChanged(nameof(WorkerConfigSourceDescription));
        OnPropertyChanged(nameof(EmptyExecutionTraceVisibility));
    }

    private void SyncExecutionTrace()
    {
        ExecutionTraceEntries.Clear();
        foreach (string executionTraceEntry in conversationOrchestrator.ExecutionTrace)
        {
            ExecutionTraceEntries.Add(executionTraceEntry);
        }
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
