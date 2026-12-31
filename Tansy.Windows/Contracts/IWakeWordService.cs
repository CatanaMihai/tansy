namespace Tansy.Windows.Contracts;

// Local, always-on wake-word listener (plan §5). Raises events when the wake word
// ("tansy") or a stop phrase ("tansy stop", "stop listening", "cancel that") is
// heard. Implementations should be cheap and run entirely on-device so the mic is
// not streamed to the cloud while idle.
public interface IWakeWordService
{
    event EventHandler? WakeWordDetected;
    event EventHandler? StopPhraseDetected;

    // While Tansy talks, the microphone also hears Tansy.
    bool IsAssistantSpeaking { get; set; }

    bool IsSupported { get; }

    Task StartAsync(CancellationToken cancellationToken);
    Task StopAsync(CancellationToken cancellationToken);

    // Temporarily suspend recognition (e.g. while a full transcription turn is
    // capturing the microphone) and resume afterwards.
    void Pause();
    void Resume();
}
