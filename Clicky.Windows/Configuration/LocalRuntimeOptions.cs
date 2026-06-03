namespace Clicky.Windows.Configuration;

public sealed class LocalRuntimeOptions
{
    public string OllamaBaseUrl { get; init; } = "http://127.0.0.1:11434";
    public string OllamaModel { get; init; } = "llava:7b";
    public string WhisperExecutablePath { get; init; } = "";
    public string WhisperModelPath { get; init; } = "";
    public string WhisperLanguage { get; init; } = "en";
    public string LocalTtsVoiceName { get; init; } = "";
}
