namespace Tansy.Windows.Configuration;

public sealed class LocalRuntimeOptions
{
    public const string DefaultKokoroFolderPath = @"C:\tools\kokoro";
    public const string DefaultKokoroVoiceName = "af_heart";
    // Slightly unhurried, because explanations are easier to follow that way.
    public const double DefaultVoiceSpeed = 0.95;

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
    public string KokoroFolderPath { get; init; } = DefaultKokoroFolderPath;
    public string KokoroVoiceName { get; init; } = DefaultKokoroVoiceName;
    // Holds an openWakeWord model for the wake word, if there is one.
    public string WakeWordModelFolderPath { get; init; } = @"C:\tools\wake-word";
    // 1 is the voice's normal pace.
    public double VoiceSpeed { get; init; } = DefaultVoiceSpeed;
}
