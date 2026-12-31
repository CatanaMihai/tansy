using Tansy.Windows.Models;
using Tansy.Windows.Models.Desktop;

namespace Tansy.Windows.Contracts;

public interface IDesktopPlanningClient
{
    Task<AssistantPlanResponse> PlanActionsAsync(
        DesktopPlanningRequest request,
        Action<ChatStreamUpdate> onNarrationUpdate,
        CancellationToken cancellationToken);
}
