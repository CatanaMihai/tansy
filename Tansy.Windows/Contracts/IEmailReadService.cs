using Tansy.Windows.Models.Assistant;

namespace Tansy.Windows.Contracts;

public interface IEmailReadService
{
    Task<ConnectorReadResult> ReadAsync(string normalizedTranscript, CancellationToken cancellationToken);
}
