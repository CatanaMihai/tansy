using Clicky.Windows.Models.Desktop;

namespace Clicky.Windows.Contracts;

public interface IWindowInventoryService
{
    IReadOnlyList<WindowInfo> GetOpenWindows();
    WindowInfo? GetForegroundWindow();
    IReadOnlyList<WindowInfo> FindWindowsByAppName(string appName);
    IReadOnlyList<WindowInfo> FindWindowsByTitleFragment(string titleFragment);
}
