using Tansy.Windows.Models;

namespace Tansy.Windows.Contracts;

public interface ITranscriptionProvider
{
    event EventHandler<string>? PartialTranscriptUpdated;

    Task StartStreamingSessionAsync(CancellationToken cancellationToken);
    Task<FinalTranscriptResult> StopStreamingSessionAsync(CancellationToken cancellationToken);
    Task CancelStreamingSessionAsync(CancellationToken cancellationToken);
}
