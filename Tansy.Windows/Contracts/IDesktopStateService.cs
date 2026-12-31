using Tansy.Windows.Models;
using Tansy.Windows.Models.Desktop;
using Tansy.Windows.Models.Memory;

namespace Tansy.Windows.Contracts;

public interface IDesktopStateService
{
    Task<DesktopObservation> CaptureObservationAsync(
        IReadOnlyList<string> likelyMentionedApps,
        IReadOnlyList<CompanionScreenCapture> screenCaptures,
        TaskMemory taskMemory,
        string previousExecutionSummary,
        CancellationToken cancellationToken);
}
