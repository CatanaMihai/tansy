using Clicky.Windows.Models;
using Clicky.Windows.Models.Desktop;
using Clicky.Windows.Models.Memory;

namespace Clicky.Windows.Contracts;

public interface IDesktopStateService
{
    Task<DesktopObservation> CaptureObservationAsync(
        IReadOnlyList<string> likelyMentionedApps,
        IReadOnlyList<CompanionScreenCapture> screenCaptures,
        TaskMemory taskMemory,
        string previousExecutionSummary,
        CancellationToken cancellationToken);
}
