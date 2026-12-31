using Clicky.Windows.Configuration;
using Clicky.Windows.Contracts;
using Clicky.Windows.Core;
using Clicky.Windows.Services.Audio;
using Clicky.Windows.Services.Assistant;
using Clicky.Windows.Services.Chat;
using Clicky.Windows.Services.Chat.Subscription;
using Clicky.Windows.Services.Desktop;
using Clicky.Windows.Services.Desktop.Interaction;
using Clicky.Windows.Services.Notes;
using Clicky.Windows.Services.Overlay;
using Clicky.Windows.Services.Permissions;
using Clicky.Windows.Services.ScreenCapture;
using Clicky.Windows.Services.Shortcuts;
using Clicky.Windows.Services.Speech;
using Clicky.Windows.Services.Transcription;
using Clicky.Windows.Services.Tray;
using Clicky.Windows.ViewModels;
using Clicky.Windows.Infrastructure;
using System.Windows;

namespace Clicky.Windows;

public partial class App : System.Windows.Application
{
    private readonly SingleInstance singleInstance = new();
    private ISystemControlService? systemControlService;
    private MainWindow? mainWindow;
    private TrayIconManager? trayIconManager;
    private WindowsAppSettingsStore? windowsAppSettingsStore;
    private ISubscriptionCliRunner? subscriptionCliRunner;
    private ISpeechPlaybackClient? speechPlaybackClient;
    private ThemeService? themeService;

    public App()
    {
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        RegisterGlobalExceptionHandlers();

        bool startsInBackground = e.Args.Contains("--background");
        if (!singleInstance.TryBecomeRunningCopy(e.Args.Contains(SingleInstance.RestartArgument)))
        {
            ClickyWindowsLogger.Log("App: Clicky is already running, so this copy is closing.");
            if (!startsInBackground)
            {
                singleInstance.AskRunningCopyToOpen();
            }

            Shutdown();
            return;
        }

        windowsAppSettingsStore = new WindowsAppSettingsStore();
        RuntimeConfiguration runtimeConfiguration = WorkerProxyOptions.Load(windowsAppSettingsStore);
        WorkerProxyOptions workerProxyOptions = runtimeConfiguration.WorkerProxyOptions;
        LocalRuntimeOptions localRuntimeOptions = runtimeConfiguration.LocalRuntimeOptions;
        RuntimeCapabilityProfileService runtimeCapabilityProfileService = new(runtimeConfiguration.RuntimeMode);
        UiPreferences uiPreferences = UiPreferences.Load(windowsAppSettingsStore.SettingsDirectoryPath);
        themeService = new ThemeService(uiPreferences);
        MemoryStore memoryStore = new(windowsAppSettingsStore.SettingsDirectoryPath);
        SpeechUnderstandingService speechUnderstandingService = new();
        ContextWindowPolicyService contextWindowPolicyService = new();
        WorkerCalendarReadService calendarReadService = new(workerProxyOptions);
        WorkerEmailReadService emailReadService = new(workerProxyOptions);
        WorkerMusicPlaybackSkill musicPlaybackSkill = new();
        LearningSkill learningSkill = new(runtimeConfiguration.LifeTrackerOptions);

        IScreenCaptureService screenCaptureService = new WindowsScreenCaptureService();
        IGlobalPushToTalkService globalPushToTalkService = new GlobalPushToTalkService();
        IOverlayPointerService overlayPointerService = new OverlayPointerService();
        IPermissionService permissionService = new WindowsPermissionService();

        IWindowInventoryService windowInventoryService = new WindowInventoryService();
        IInstalledAppCatalogService installedAppCatalogService = new InstalledAppCatalogService();
        IMediaSessionService mediaSessionService = new MediaSessionService();
        systemControlService = new SystemControlService();
        IUiAutomationService uiAutomationService = new WindowsUiAutomationService();
        IApplicationWorkflowLibrary applicationWorkflowLibrary = new ApplicationWorkflowLibrary();

        IDesktopStateService desktopStateService = new DesktopStateService(
            windowInventoryService,
            installedAppCatalogService,
            mediaSessionService,
            systemControlService,
            uiAutomationService);

        NoteOverlayService noteOverlayService = new(uiPreferences);

        IDesktopActionExecutor desktopActionExecutor = new DesktopActionExecutor(
            mediaSessionService,
            systemControlService,
            installedAppCatalogService,
            windowInventoryService,
            uiAutomationService,
            applicationWorkflowLibrary,
            noteOverlayService);

        IChatClient chatClient;
        ITranscriptionProvider transcriptionProvider;
        IDesktopPlanningClient desktopPlanningClient;

        if (runtimeConfiguration.RuntimeMode == "local")
        {
            chatClient = new LocalOllamaChatClient(localRuntimeOptions);
            speechPlaybackClient = CreateSpeechPlaybackClient(runtimeConfiguration.RuntimeMode, localRuntimeOptions, workerProxyOptions);
            transcriptionProvider = new LocalWhisperCliTranscriptionProvider(localRuntimeOptions);
            desktopPlanningClient = new LocalOllamaDesktopPlanningClient(localRuntimeOptions);
        }
        else if (SubscriptionOptions.IsSubscriptionRuntimeMode(runtimeConfiguration.RuntimeMode))
        {
            subscriptionCliRunner = runtimeConfiguration.RuntimeMode == SubscriptionOptions.CodexRuntimeMode
                ? new CodexCliRunner(runtimeConfiguration.SubscriptionOptions)
                : new ClaudeCodeCliRunner(runtimeConfiguration.SubscriptionOptions);
            chatClient = new SubscriptionChatClient(subscriptionCliRunner);
            speechPlaybackClient = CreateSpeechPlaybackClient(runtimeConfiguration.RuntimeMode, localRuntimeOptions, workerProxyOptions);
            transcriptionProvider = new LocalWhisperCliTranscriptionProvider(localRuntimeOptions);
            desktopPlanningClient = new SubscriptionDesktopPlanningClient(subscriptionCliRunner);
        }
        else
        {
            chatClient = new ClaudeChatClient(workerProxyOptions);
            speechPlaybackClient = CreateSpeechPlaybackClient(runtimeConfiguration.RuntimeMode, localRuntimeOptions, workerProxyOptions);
            transcriptionProvider = new AssemblyAIStreamingTranscriptionProvider(workerProxyOptions);
            desktopPlanningClient = new ClaudeDesktopPlanningClient(workerProxyOptions);
        }

        PageStudySkill pageStudySkill = new(chatClient, screenCaptureService, uiAutomationService, noteOverlayService, learningSkill);
        IntentGateService intentGateService = new(
            musicPlaybackSkill,
            calendarReadService,
            emailReadService,
            learningSkill,
            pageStudySkill,
            SubscriptionOptions.IsSubscriptionRuntimeMode(runtimeConfiguration.RuntimeMode));

        IWakeWordService? wakeWordService = runtimeConfiguration.InteractionOptions.WakeWordEnabled
            ? new WindowsSpeechWakeWordService(
                runtimeConfiguration.InteractionOptions.WakeWord,
                new WakeWordVerifier(runtimeConfiguration.LocalRuntimeOptions))
            : null;

        ConversationOrchestrator conversationOrchestrator = new(
            desktopPlanningClient,
            chatClient,
            transcriptionProvider,
            speechPlaybackClient,
            screenCaptureService,
            globalPushToTalkService,
            overlayPointerService,
            permissionService,
            desktopStateService,
            desktopActionExecutor,
            systemControlService,
            mediaSessionService,
            speechUnderstandingService,
            memoryStore,
            intentGateService,
            contextWindowPolicyService,
            new ReadingContextService(screenCaptureService),
            SubscriptionOptions.IsSubscriptionRuntimeMode(runtimeConfiguration.RuntimeMode),
            runtimeCapabilityProfileService.CurrentProfile,
            wakeWordService,
            runtimeConfiguration.InteractionOptions,
            runtimeConfiguration.RuntimeMode == "local" ? localRuntimeOptions.OllamaBaseUrl : workerProxyOptions.BaseUrl,
            runtimeConfiguration.RuntimeMode switch
            {
                "local" => $"Local mode via Ollama model {localRuntimeOptions.OllamaModel}",
                SubscriptionOptions.ClaudeRuntimeMode => "Your Claude subscription, through Claude Code",
                SubscriptionOptions.CodexRuntimeMode => "Your ChatGPT subscription, through Codex",
                _ => workerProxyOptions.SourceDescription
            },
            noteOverlayService);

        NotesViewModel notesViewModel = new(new NotesStore(windowsAppSettingsStore.SettingsDirectoryPath), uiPreferences);
        MainWindowViewModel mainWindowViewModel = new(
            conversationOrchestrator,
            runtimeConfiguration,
            windowsAppSettingsStore,
            notesViewModel,
            uiPreferences);

        mainWindow = new MainWindow();
        mainWindow.Initialize(mainWindowViewModel, conversationOrchestrator, noteOverlayService);
        noteOverlayService.Initialize(notesViewModel.Add, note =>
        {
            notesViewModel.Reveal(note);
            mainWindow.ShowNotes();
        });
        // "--background" starts in the tray, without a window taking over the screen.
        if (!startsInBackground)
        {
            mainWindow.Show();
            mainWindow.Activate();
        }

        singleInstance.WhenAskedToOpen(() => Dispatcher.BeginInvoke(mainWindow.BringForward));

        trayIconManager = new TrayIconManager(mainWindow, conversationOrchestrator);
        trayIconManager.Initialize();

        _ = uiPreferences.StartsListeningOnLaunch
            ? conversationOrchestrator.StartAsync()
            : conversationOrchestrator.RefreshPermissionsAsync();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        systemControlService?.RestoreAfterListening();
        subscriptionCliRunner?.Dispose();
        trayIconManager?.Dispose();
        themeService?.Dispose();
        (speechPlaybackClient as IDisposable)?.Dispose();
        base.OnExit(e);
    }

    private void RegisterGlobalExceptionHandlers()
    {
        DispatcherUnhandledException += (_, eventArgs) =>
        {
            ClickyWindowsLogger.LogException("DispatcherUnhandledException", eventArgs.Exception);
        };

        AppDomain.CurrentDomain.UnhandledException += (_, eventArgs) =>
        {
            if (eventArgs.ExceptionObject is Exception exception)
            {
                ClickyWindowsLogger.LogException("AppDomainUnhandledException", exception);
            }
            else
            {
                ClickyWindowsLogger.Log($"AppDomainUnhandledException: {eventArgs.ExceptionObject}");
            }
        };

        TaskScheduler.UnobservedTaskException += (_, eventArgs) =>
        {
            ClickyWindowsLogger.LogException("TaskSchedulerUnobservedTaskException", eventArgs.Exception);
            eventArgs.SetObserved();
        };
    }

    private static ISpeechPlaybackClient CreateSpeechPlaybackClient(
        string runtimeMode,
        LocalRuntimeOptions localRuntimeOptions,
        WorkerProxyOptions workerProxyOptions)
    {
        // Only Worker mode has a paid ElevenLabs voice to default to.
        string configuredProvider = string.IsNullOrWhiteSpace(localRuntimeOptions.TtsProvider)
            ? runtimeMode == "local" || SubscriptionOptions.IsSubscriptionRuntimeMode(runtimeMode) ? "windows" : "worker"
            : localRuntimeOptions.TtsProvider.Trim().ToLowerInvariant();

        return configuredProvider switch
        {
            "worker" => CreateWorkerSpeechPlaybackClient(localRuntimeOptions, workerProxyOptions),
            "kokoro" => WithPiperBackup(new KokoroSpeechPlaybackClient(localRuntimeOptions), localRuntimeOptions),
            "piper" => new PiperSpeechPlaybackClient(localRuntimeOptions),
            "windows" => new WindowsSpeechPlaybackClient(localRuntimeOptions),
            _ => runtimeMode == "local"
                ? new WindowsSpeechPlaybackClient(localRuntimeOptions)
                : CreateWorkerSpeechPlaybackClient(localRuntimeOptions, workerProxyOptions)
        };
    }

    private static ISpeechPlaybackClient CreateWorkerSpeechPlaybackClient(
        LocalRuntimeOptions localRuntimeOptions,
        WorkerProxyOptions workerProxyOptions) =>
        WithPiperBackup(new ElevenLabsSpeechPlaybackClient(workerProxyOptions), localRuntimeOptions);

    private static ISpeechPlaybackClient WithPiperBackup(ISpeechPlaybackClient voice, LocalRuntimeOptions localRuntimeOptions)
    {
        bool hasPiperConfigured =
            !string.IsNullOrWhiteSpace(localRuntimeOptions.PiperExecutablePath)
            && !string.IsNullOrWhiteSpace(localRuntimeOptions.PiperModelPath);

        return new FallbackSpeechPlaybackClient(
            voice,
            hasPiperConfigured
                ? new PiperSpeechPlaybackClient(localRuntimeOptions, startsAhead: false)
                : new WindowsSpeechPlaybackClient(localRuntimeOptions));
    }
}
