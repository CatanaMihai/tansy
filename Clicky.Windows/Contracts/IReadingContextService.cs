using Clicky.Windows.Models.Desktop;

namespace Clicky.Windows.Contracts;

public interface IReadingContextService
{
    Task<ReadingContext> CaptureAsync(DesktopObservation observation, CancellationToken cancellationToken);
}
