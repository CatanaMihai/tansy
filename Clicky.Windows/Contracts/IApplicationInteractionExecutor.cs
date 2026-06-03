using Clicky.Windows.Models.Desktop;

namespace Clicky.Windows.Contracts;

public interface IApplicationInteractionExecutor
{
    Task<DesktopExecutionResult> ExecuteAsync(
        DesktopAction action,
        DesktopObservation observation,
        CancellationToken cancellationToken);
}
