using Clicky.Windows.Models;

namespace Clicky.Windows.Contracts;

public interface ITranscriptionProvider
{
    event EventHandler<string>? PartialTranscriptUpdated;

    Task StartStreamingSessionAsync(CancellationToken cancellationToken);
    Task<FinalTranscriptResult> StopStreamingSessionAsync(CancellationToken cancellationToken);
    Task CancelStreamingSessionAsync(CancellationToken cancellationToken);
}
