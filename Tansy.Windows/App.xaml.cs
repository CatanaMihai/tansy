using Tansy.Windows.Configuration;
using Tansy.Windows.Contracts;
using Tansy.Windows.Core;
using Tansy.Windows.Services.Audio;
using Tansy.Windows.Services.Assistant;
using Tansy.Windows.Services.Chat;
using Tansy.Windows.Services.Chat.Subscription;
using Tansy.Windows.Services.Desktop;
using Tansy.Windows.Services.Desktop.Interaction;
using Tansy.Windows.Services.Notes;
using Tansy.Windows.Services.Overlay;
using Tansy.Windows.Services.Permissions;
using Tansy.Windows.Services.ScreenCapture;
using Tansy.Windows.Services.Shortcuts;
using Tansy.Windows.Services.Speech;
using Tansy.Windows.Services.Transcription;
using Tansy.Windows.Services.Tray;
using Tansy.Windows.ViewModels;
using Tansy.Windows.Infrastructure;
using System.Windows;

namespace Tansy.Windows;

public partial class App : System.Windows.Application
{
    private readonly SingleInstance singleInstance = new();
    private OtherAppsVolume? otherAppsVolume;
    private EchoCancelledMicrophone? microphone;
    private IWakeWordService? wakeWordService;
    private ITranscriptionProvider? transcriptionProvider;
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
            TansyWindowsLogger.Log("App: Tansy is already running, so this copy is closing.");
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
        // The first look through the installed apps takes a second, which would delay the first request.
        _ = installedAppCatalogService.GetAllInstalledAppsAsync(CancellationToken.None);
        IMediaSessionService mediaSessionService = new MediaSessionService();
        ISystemControlService systemControlService = new SystemControlService();
        otherAppsVolume = new OtherAppsVolume();
        microphone = new EchoCancelledMicrophone();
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
        IDesktopPlanningClient desktopPlanningClient;

        if (runtimeConfiguration.RuntimeMode == "local")
        {
            chatClient = new LocalOllamaChatClient(localRuntimeOptions);
            speechPlaybackClient = CreateSpeechPlaybackClient(runtimeConfiguration.RuntimeMode, localRuntimeOptions, workerProxyOptions);
            transcriptionProvider = new LocalWhisperTranscriptionProvider(localRuntimeOptions, microphone);
            desktopPlanningClient = new LocalOllamaDesktopPlanningClient(localRuntimeOptions);
        }
        else if (SubscriptionOptions.IsSubscriptionRuntimeMode(runtimeConfiguration.RuntimeMode))
        {
            subscriptionCliRunner = runtimeConfiguration.RuntimeMode == SubscriptionOptions.CodexRuntimeMode
                ? new CodexCliRunner(runtimeConfiguration.SubscriptionOptions)
                : new ClaudeCodeCliRunner(runtimeConfiguration.SubscriptionOptions);
            chatClient = new SubscriptionChatClient(subscriptionCliRunner);
            speechPlaybackClient = CreateSpeechPlaybackClient(runtimeConfiguration.RuntimeMode, localRuntimeOptions, workerProxyOptions);
            transcriptionProvider = new LocalWhisperTranscriptionProvider(localRuntimeOptions, microphone);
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

        wakeWordService = runtimeConfiguration.InteractionOptions.WakeWordEnabled
            ? new WakeWordService(runtimeConfiguration.InteractionOptions.WakeWord, microphone, localRuntimeOptions)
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
            mediaSessionService,
            otherAppsVolume,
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
        otherAppsVolume?.RestoreNow();
        (wakeWordService as IDisposable)?.Dispose();
        (transcriptionProvider as IDisposable)?.Dispose();
        microphone?.Dispose();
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
            TansyWindowsLogger.LogException("DispatcherUnhandledException", eventArgs.Exception);
        };

        AppDomain.CurrentDomain.UnhandledException += (_, eventArgs) =>
        {
            if (eventArgs.ExceptionObject is Exception exception)
            {
                TansyWindowsLogger.LogException("AppDomainUnhandledException", exception);
            }
            else
            {
                TansyWindowsLogger.Log($"AppDomainUnhandledException: {eventArgs.ExceptionObject}");
            }
        };

        TaskScheduler.UnobservedTaskException += (_, eventArgs) =>
        {
            TansyWindowsLogger.LogException("TaskSchedulerUnobservedTaskException", eventArgs.Exception);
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
