using Tansy.Windows.Models.Desktop;

namespace Tansy.Windows.Contracts;

public interface IReadingContextService
{
    Task<ReadingContext> CaptureAsync(DesktopObservation observation, CancellationToken cancellationToken);
}
