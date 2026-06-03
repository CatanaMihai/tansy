using Clicky.Windows.Models.Desktop;

namespace Clicky.Windows.Contracts;

public interface IDesktopActionExecutor
{
    Task<DesktopExecutionResult> ExecutePlanAsync(
        DesktopActionPlan plan,
        DesktopObservation currentObservation,
        CancellationToken cancellationToken);
}
