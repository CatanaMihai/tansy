namespace Clicky.Windows.Configuration;

public sealed class WindowsAppSettings
{
    public string RuntimeMode { get; init; } = SubscriptionOptions.ClaudeRuntimeMode;
    public string SubscriptionClaudeModel { get; init; } = SubscriptionOptions.DefaultClaudeModel;
    public string SubscriptionCodexModel { get; init; } = "";
    public string WorkerBaseUrl { get; init; } = WorkerProxyOptions.DefaultBaseUrl;
    public string OllamaBaseUrl { get; init; } = "http://127.0.0.1:11434";
    public string OllamaModel { get; init; } = "llava:7b";
    public string WhisperExecutablePath { get; init; } = "";
    public string WhisperModelPath { get; init; } = "";
    public string WhisperLanguage { get; init; } = "en";
    public string TtsProvider { get; init; } = "";
    public string LocalTtsVoiceName { get; init; } = "";
    public string PiperExecutablePath { get; init; } = "";
    public string PiperModelPath { get; init; } = "";
    public int? PiperSpeakerId { get; init; }
    public string KokoroFolderPath { get; init; } = LocalRuntimeOptions.DefaultKokoroFolderPath;
    public string KokoroVoiceName { get; init; } = LocalRuntimeOptions.DefaultKokoroVoiceName;
    // 1 is the voice's normal pace.
    public double VoiceSpeed { get; init; } = LocalRuntimeOptions.DefaultVoiceSpeed;

    public string LifeTrackerApiUrl { get; init; } = LifeTrackerOptions.DefaultBaseUrl;

    // Hybrid interaction (plan §5). Push-to-talk always remains; these are opt-in.
    public bool WakeWordEnabled { get; init; } = false;
    public string WakeWord { get; init; } = "clicky";
    public bool ContinuousConversationEnabled { get; init; } = true;
    public int ContinuousTimeoutSeconds { get; init; } = 8;
}
