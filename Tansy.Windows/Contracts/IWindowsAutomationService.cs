using Tansy.Windows.Models;

namespace Tansy.Windows.Contracts;

public interface IWindowsAutomationService
{
    Task<WindowsAutomationResult> TryExecuteAsync(
        string userRequest,
        IReadOnlyList<CompanionScreenCapture> availableScreens,
        CancellationToken cancellationToken);
}
