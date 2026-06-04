using Clicky.Windows.Models.Assistant;

namespace Clicky.Windows.Contracts;

public interface IEmailReadService
{
    Task<ConnectorReadResult> ReadAsync(string normalizedTranscript, CancellationToken cancellationToken);
}
