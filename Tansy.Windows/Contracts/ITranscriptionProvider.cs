using Tansy.Windows.Models;

namespace Tansy.Windows.Contracts;

public interface ITranscriptionProvider
{
    event EventHandler<string>? PartialTranscriptUpdated;

    // Whether the user has finished their request, or null when the provider cannot tell and the
    // caller should wait for a pause.
    bool? IsRequestComplete => null;

    Task StartStreamingSessionAsync(CancellationToken cancellationToken);

    // Includes what was said right after the wake word, while it was still being checked. The
    // wake word itself is left out of the transcript.
    Task StartStreamingSessionAsync(WakeCall wakeCall, CancellationToken cancellationToken) =>
        StartStreamingSessionAsync(cancellationToken);

    Task<FinalTranscriptResult> StopStreamingSessionAsync(CancellationToken cancellationToken);
    Task CancelStreamingSessionAsync(CancellationToken cancellationToken);
}
