using Tansy.Windows.Models.Desktop;

namespace Tansy.Windows.Contracts;

public interface IApplicationInteractionExecutor
{
    Task<DesktopExecutionResult> ExecuteAsync(
        DesktopAction action,
        DesktopObservation observation,
        CancellationToken cancellationToken);
}
