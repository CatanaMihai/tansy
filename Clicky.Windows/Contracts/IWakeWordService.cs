namespace Clicky.Windows.Contracts;

// Local, always-on wake-word listener (plan §5). Raises events when the wake word
// ("clicky") or a stop phrase ("clicky stop", "stop listening", "cancel that") is
// heard. Implementations should be cheap and run entirely on-device so the mic is
// not streamed to the cloud while idle.
public interface IWakeWordService
{
    event EventHandler? WakeWordDetected;
    event EventHandler? StopPhraseDetected;

    // While Clicky talks, the microphone also hears Clicky.
    bool IsAssistantSpeaking { get; set; }

    bool IsSupported { get; }

    Task StartAsync(CancellationToken cancellationToken);
    Task StopAsync(CancellationToken cancellationToken);

    // Temporarily suspend recognition (e.g. while a full transcription turn is
    // capturing the microphone) and resume afterwards.
    void Pause();
    void Resume();
}
