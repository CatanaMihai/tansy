using Tansy.Windows.Models.Desktop;

namespace Tansy.Windows.Contracts;

public interface IApplicationWorkflowLibrary
{
    bool TryCreateWorkflow(
        DesktopAction action,
        DesktopObservation observation,
        out string workflowName,
        out IReadOnlyList<ApplicationWorkflowStep> workflowSteps);
}
