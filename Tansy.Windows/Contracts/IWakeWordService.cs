using Tansy.Windows.Models;

namespace Tansy.Windows.Contracts;

// Listens for the wake word all the time, also while the assistant is thinking or talking, so
// that calling it again interrupts it. Everything runs on this computer.
public interface IWakeWordService
{
    event EventHandler<WakeCall>? WakeWordDetected;

    bool IsSupported { get; }

    Task StartAsync(CancellationToken cancellationToken);
    Task StopAsync(CancellationToken cancellationToken);

    // Used while a request is being recorded.
    void Pause();
    void Resume();
}
