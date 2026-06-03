using Clicky.Windows.Models;

namespace Clicky.Windows.Contracts;

public interface IWindowsAutomationService
{
    Task<WindowsAutomationResult> TryExecuteAsync(
        string userRequest,
        IReadOnlyList<CompanionScreenCapture> availableScreens,
        CancellationToken cancellationToken);
}
