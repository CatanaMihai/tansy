using Tansy.Windows.Models;

namespace Tansy.Windows.Contracts;

public interface IOverlayPointerService
{
    Task ShowStandbyAsync(CancellationToken cancellationToken);
    Task ShowListeningAsync(CancellationToken cancellationToken);
    Task ShowProcessingAsync(CancellationToken cancellationToken);
    Task ShowExecutingAsync(CancellationToken cancellationToken);
    Task ShowExecutingAtAsync(PointInstruction pointInstruction, IReadOnlyList<CompanionScreenCapture> screenCaptures, CancellationToken cancellationToken);
    Task ShowResponseTextAsync(string responseText, CancellationToken cancellationToken);
    Task PointToAsync(PointInstruction pointInstruction, IReadOnlyList<CompanionScreenCapture> screenCaptures, CancellationToken cancellationToken);
    // Points at a place in physical desktop pixels, without the words next to it.
    Task PointToScreenAsync(double physicalX, double physicalY, CancellationToken cancellationToken);
    // Leaves the arrow where it points until the mouse gets there, and then goes back to resting.
    Task WaitAtTargetAsync(CancellationToken cancellationToken);
    Task HideAsync(CancellationToken cancellationToken);
}
