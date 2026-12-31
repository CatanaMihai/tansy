namespace Clicky.Windows.Configuration;

public sealed class WorkerProxyOptions
{
    public const string DefaultBaseUrl = "https://your-worker-name.your-subdomain.workers.dev";

    public string BaseUrl { get; init; } = DefaultBaseUrl;
    public string SourceDescription { get; init; } = "Default placeholder";

    public string ChatUrl => $"{BaseUrl.TrimEnd('/')}/chat";
    public string PlanUrl => $"{BaseUrl.TrimEnd('/')}/plan";
    public string TtsUrl => $"{BaseUrl.TrimEnd('/')}/tts";
    public string TranscribeTokenUrl => $"{BaseUrl.TrimEnd('/')}/transcribe-token";
    public string CalendarReadUrl => $"{BaseUrl.TrimEnd('/')}/calendar/read";
    public string EmailReadUrl => $"{BaseUrl.TrimEnd('/')}/email/read";

    public static RuntimeConfiguration Load(WindowsAppSettingsStore windowsAppSettingsStore)
    {
        WindowsAppSettings windowsAppSettings = windowsAppSettingsStore.Load();

        string? environmentConfiguredBaseUrl =
            Environment.GetEnvironmentVariable("CLICKY_WINDOWS_WORKER_BASE_URL")
            ?? Environment.GetEnvironmentVariable("CLICKY_WORKER_BASE_URL");

        WorkerProxyOptions workerProxyOptions;
        if (!string.IsNullOrWhiteSpace(environmentConfiguredBaseUrl))
        {
            workerProxyOptions = new WorkerProxyOptions
            {
                BaseUrl = environmentConfiguredBaseUrl.Trim(),
                SourceDescription = "Environment variable"
            };
        }
        else if (!string.IsNullOrWhiteSpace(windowsAppSettings.WorkerBaseUrl))
        {
            workerProxyOptions = new WorkerProxyOptions
            {
                BaseUrl = windowsAppSettings.WorkerBaseUrl.Trim(),
                SourceDescription = "Local settings file"
            };
        }
        else
        {
            workerProxyOptions = new WorkerProxyOptions
            {
                BaseUrl = DefaultBaseUrl,
                SourceDescription = "Default placeholder"
            };
        }

        string lifeTrackerBaseUrl =
            Environment.GetEnvironmentVariable("LIFE_TRACKER_API_URL")?.Trim()
            ?? windowsAppSettings.LifeTrackerApiUrl;
        LifeTrackerOptions lifeTrackerOptions = new()
        {
            BaseUrl = string.IsNullOrWhiteSpace(lifeTrackerBaseUrl) ? LifeTrackerOptions.DefaultBaseUrl : lifeTrackerBaseUrl
        };

        return new RuntimeConfiguration
        {
            RuntimeMode = string.IsNullOrWhiteSpace(windowsAppSettings.RuntimeMode) ? SubscriptionOptions.ClaudeRuntimeMode : windowsAppSettings.RuntimeMode.Trim().ToLowerInvariant(),
            WorkerProxyOptions = workerProxyOptions,
            LifeTrackerOptions = lifeTrackerOptions,
            SubscriptionOptions = new SubscriptionOptions
            {
                ClaudeModel = windowsAppSettings.SubscriptionClaudeModel,
                CodexModel = windowsAppSettings.SubscriptionCodexModel
            },
            LocalRuntimeOptions = new LocalRuntimeOptions
            {
                OllamaBaseUrl = windowsAppSettings.OllamaBaseUrl,
                OllamaModel = windowsAppSettings.OllamaModel,
                WhisperExecutablePath = windowsAppSettings.WhisperExecutablePath,
                WhisperModelPath = windowsAppSettings.WhisperModelPath,
                WhisperLanguage = windowsAppSettings.WhisperLanguage,
                TtsProvider = windowsAppSettings.TtsProvider,
                LocalTtsVoiceName = windowsAppSettings.LocalTtsVoiceName,
                PiperExecutablePath = windowsAppSettings.PiperExecutablePath,
                PiperModelPath = windowsAppSettings.PiperModelPath,
                PiperSpeakerId = windowsAppSettings.PiperSpeakerId,
                KokoroFolderPath = windowsAppSettings.KokoroFolderPath,
                KokoroVoiceName = windowsAppSettings.KokoroVoiceName,
                VoiceSpeed = Math.Clamp(windowsAppSettings.VoiceSpeed, 0.5, 2)
            },
            InteractionOptions = new AssistantInteractionOptions
            {
                WakeWordEnabled = windowsAppSettings.WakeWordEnabled,
                WakeWord = string.IsNullOrWhiteSpace(windowsAppSettings.WakeWord) ? "clicky" : windowsAppSettings.WakeWord.Trim().ToLowerInvariant(),
                ContinuousConversationEnabled = windowsAppSettings.ContinuousConversationEnabled,
                ContinuousTimeoutSeconds = windowsAppSettings.ContinuousTimeoutSeconds <= 0 ? 8 : windowsAppSettings.ContinuousTimeoutSeconds
            }
        };
    }
}
