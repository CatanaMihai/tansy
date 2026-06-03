using Clicky.Windows.Models;
using Clicky.Windows.Models.Desktop;

namespace Clicky.Windows.Contracts;

public interface IDesktopPlanningClient
{
    Task<AssistantPlanResponse> PlanActionsAsync(
        DesktopPlanningRequest request,
        Action<ChatStreamUpdate> onNarrationUpdate,
        CancellationToken cancellationToken);
}
