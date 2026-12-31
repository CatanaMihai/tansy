using Tansy.Windows.Models.Desktop;

namespace Tansy.Windows.Contracts;

public interface IDesktopActionExecutor
{
    Task<DesktopExecutionResult> ExecutePlanAsync(
        DesktopActionPlan plan,
        DesktopObservation currentObservation,
        CancellationToken cancellationToken);
}
