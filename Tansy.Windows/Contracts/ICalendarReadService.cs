using Tansy.Windows.Models.Assistant;

namespace Tansy.Windows.Contracts;

public interface ICalendarReadService
{
    Task<ConnectorReadResult> ReadAsync(string normalizedTranscript, CancellationToken cancellationToken);
}
