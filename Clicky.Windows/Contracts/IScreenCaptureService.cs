using Clicky.Windows.Models;

namespace Clicky.Windows.Contracts;

public interface IScreenCaptureService
{
    Task<IReadOnlyList<CompanionScreenCapture>> CaptureAllScreensAsync(CancellationToken cancellationToken);
}
