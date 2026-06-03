using Clicky.Windows.Models;

namespace Clicky.Windows.Contracts;

public interface IOverlayPointerService
{
    Task ShowStandbyAsync(CancellationToken cancellationToken);
    Task ShowListeningAsync(CancellationToken cancellationToken);
    Task ShowProcessingAsync(CancellationToken cancellationToken);
    Task ShowExecutingAsync(CancellationToken cancellationToken);
    Task ShowExecutingAtAsync(PointInstruction pointInstruction, IReadOnlyList<CompanionScreenCapture> screenCaptures, CancellationToken cancellationToken);
    Task ShowResponseTextAsync(string responseText, CancellationToken cancellationToken);
    Task PointToAsync(PointInstruction pointInstruction, IReadOnlyList<CompanionScreenCapture> screenCaptures, CancellationToken cancellationToken);
    Task HideAsync(CancellationToken cancellationToken);
}
