using Clicky.Windows.Models.Desktop;

namespace Clicky.Windows.Contracts;

public interface IApplicationWorkflowLibrary
{
    bool TryCreateWorkflow(
        DesktopAction action,
        DesktopObservation observation,
        out string workflowName,
        out IReadOnlyList<ApplicationWorkflowStep> workflowSteps);
}
