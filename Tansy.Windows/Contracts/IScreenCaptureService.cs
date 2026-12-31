using Tansy.Windows.Models;
using Tansy.Windows.Models.Desktop;

namespace Tansy.Windows.Contracts;

public interface IScreenCaptureService
{
    Task<IReadOnlyList<CompanionScreenCapture>> CaptureAllScreensAsync(CancellationToken cancellationToken);

    // A sharper picture of one window, for reading. A very wide window is cropped around the
    // mouse, or around centerX when given. Returns null if it cannot be captured.
    CompanionScreenCapture? CaptureWindowCloseUp(WindowInfo window, int? centerX = null);
}
