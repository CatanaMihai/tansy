using Tansy.Windows.Models.Desktop;

namespace Tansy.Windows.Services.Desktop;

// Works out which open window an action means. Open windows are listed from front to back, so with
// several equally good matches the one used last wins.
internal static class WindowFinder
{
    // The window in use when the action names none.
    public static WindowInfo? Find(DesktopActionTarget? target, DesktopObservation observation)
    {
        if (string.IsNullOrWhiteSpace(target?.AppName)
            && string.IsNullOrWhiteSpace(target?.ProcessName)
            && string.IsNullOrWhiteSpace(target?.WindowTitle)
            && target?.WindowHandleHint is null)
        {
            return observation.Reading?.Window ?? observation.ForegroundWindow;
        }

        return FindByHandle(target, observation)
            ?? FindByTitle(target, observation)
            ?? FindAll(target?.AppName ?? target?.ProcessName ?? "", observation.OpenWindows).FirstOrDefault();
    }

    // Null when no window has the title, for example because it belongs to a browser tab in the background.
    public static WindowInfo? FindExact(DesktopActionTarget? target, DesktopObservation observation) =>
        FindByHandle(target, observation) ?? FindByTitle(target, observation);

    public static IReadOnlyList<WindowInfo> FindAll(string appName, IReadOnlyList<WindowInfo> windows)
    {
        string wanted = Simplify(appName);
        if (wanted.Length == 0)
        {
            return [];
        }

        // A web page about an app has its name in the title too, so the app itself comes first.
        List<WindowInfo> appWindows = windows.Where(window => IsApp(window, wanted)).ToList();
        return appWindows.Count > 0
            ? appWindows
            : windows.Where(window => Simplify(window.Title).Contains(wanted)).ToList();
    }

    // Letters and digits only. Edge, for one, has an invisible character in its window titles.
    public static string Simplify(string? text) =>
        new((text ?? "").ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    private static WindowInfo? FindByHandle(DesktopActionTarget? target, DesktopObservation observation) =>
        target?.WindowHandleHint is long handle
            ? observation.OpenWindows.FirstOrDefault(window => window.Handle == new IntPtr(handle))
            : null;

    private static WindowInfo? FindByTitle(DesktopActionTarget? target, DesktopObservation observation)
    {
        string wantedTitle = Simplify(target?.WindowTitle);
        if (wantedTitle.Length == 0)
        {
            return null;
        }

        IReadOnlyList<WindowInfo> candidates = string.IsNullOrWhiteSpace(target?.AppName)
            ? observation.OpenWindows
            : FindAll(target.AppName, observation.OpenWindows);
        return candidates.FirstOrDefault(window => Simplify(window.Title) == wantedTitle)
            ?? candidates.FirstOrDefault(window => Simplify(window.Title).Contains(wantedTitle));
    }

    private static bool IsApp(WindowInfo window, string wanted)
    {
        string processName = Simplify(window.ProcessName);
        string appName = Simplify(window.AppName);
        return processName.Contains(wanted)
            || appName.Contains(wanted)
            || (appName.Length > 3 && wanted.Contains(appName))
            || (processName.Length > 3 && wanted.Contains(processName))
            || (wanted is "browser" or "webbrowser" && BrowserProcessNames.Contains(processName));
    }

    private static readonly string[] BrowserProcessNames = ["brave", "chrome", "msedge", "firefox", "opera", "vivaldi"];
}
