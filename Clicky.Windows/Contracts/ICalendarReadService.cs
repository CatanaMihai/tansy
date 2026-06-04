using Clicky.Windows.Models.Assistant;

namespace Clicky.Windows.Contracts;

public interface ICalendarReadService
{
    Task<ConnectorReadResult> ReadAsync(string normalizedTranscript, CancellationToken cancellationToken);
}
