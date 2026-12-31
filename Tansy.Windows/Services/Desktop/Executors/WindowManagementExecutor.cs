using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Tansy.Windows.Contracts;
using Tansy.Windows.Infrastructure;
using Tansy.Windows.Models;
using Tansy.Windows.Models.Desktop;

namespace Tansy.Windows.Services.Desktop.Executors;

public sealed class WindowManagementExecutor
{
    private readonly IInstalledAppCatalogService installedAppCatalogService;

    public WindowManagementExecutor(IInstalledAppCatalogService installedAppCatalogService)
    {
        this.installedAppCatalogService = installedAppCatalogService;
    }

    public async Task<DesktopExecutionResult> OpenAppAsync(
        DesktopAction action,
        DesktopObservation observation,
        CancellationToken cancellationToken)
    {
        string appName = action.Target?.AppName ?? action.Target?.WindowTitle ?? "";
        if (string.IsNullOrWhiteSpace(appName))
        {
            return Fail(action, "i'm not sure which app you want me to open.");
        }

        InstalledApp? installedApp = await ResolveAppAsync(appName, cancellationToken);

        // If it's already open, just focus it.
        if (installedApp is not null)
        {
            WindowInfo? existing = WindowFinder.FindExact(action.Target, observation)
                ?? FindWindowForApp(installedApp, observation.OpenWindows);
            if (existing is not null)
            {
                return FocusWindow(existing, action.DisplayNumber, observation);
            }
        }
        else
        {
            // Even with no catalog entry, the window might already be open.
            WindowInfo? openWindow = WindowFinder.Find(action.Target, observation);
            if (openWindow is not null)
            {
                return FocusWindow(openWindow, action.DisplayNumber, observation);
            }
        }

        string locationPart = action.DisplayNumber.HasValue
            ? $" on screen {action.DisplayNumber.Value}"
            : "";

        // Build an ordered list of launch strategies and try each in turn.
        List<string> launchTargets = BuildLaunchTargets(installedApp, appName);
        string displayName = (installedApp?.DisplayName ?? appName).ToLowerInvariant();

        foreach (string target in launchTargets)
        {
            try
            {
                // Store/UWP apps are surfaced as "shell:AppsFolder\<AUMID>" and must
                // be launched through Explorer rather than started directly.
                ProcessStartInfo startInfo = target.StartsWith("shell:AppsFolder", StringComparison.OrdinalIgnoreCase)
                    ? new ProcessStartInfo("explorer.exe", $"\"{target}\"") { UseShellExecute = true }
                    : new ProcessStartInfo { FileName = target, UseShellExecute = true };

                Process.Start(startInfo);

                TansyWindowsLogger.Log($"WindowManagementExecutor: launched {displayName} via '{target}'.");
                return Success($"opened {displayName}{locationPart}.");
            }
            catch (Exception ex)
            {
                TansyWindowsLogger.Log($"WindowManagementExecutor: launch attempt '{target}' for {displayName} failed: {ex.Message}");
            }
        }

        return Fail(action, $"i couldn't launch {displayName} — it may not be installed.");
    }

    private async Task<InstalledApp?> ResolveAppAsync(string appName, CancellationToken cancellationToken)
    {
        try
        {
            IReadOnlyList<InstalledApp> matches = await installedAppCatalogService.FindMatchingAppsAsync(appName, cancellationToken);
            return matches.FirstOrDefault();
        }
        catch (Exception ex)
        {
            TansyWindowsLogger.LogException("WindowManagementExecutor.ResolveAppAsync", ex);
            return null;
        }
    }

    private static List<string> BuildLaunchTargets(InstalledApp? installedApp, string appName)
    {
        List<string> targets = [];

        if (installedApp is not null)
        {
            bool hasValidExe = !string.IsNullOrWhiteSpace(installedApp.ExecutablePath)
                && (File.Exists(installedApp.ExecutablePath) || !Path.IsPathRooted(installedApp.ExecutablePath));
            if (hasValidExe)
            {
                targets.Add(installedApp.ExecutablePath);
            }

            if (!string.IsNullOrWhiteSpace(installedApp.UriScheme))
            {
                targets.Add(installedApp.UriScheme);
            }
        }

        // Last resort: let the Windows shell resolve a bare command name
        // (works for things on PATH like notepad, calc, msedge, etc.).
        string bareName = (appName ?? "").Trim().ToLowerInvariant().Replace(" ", "");
        if (bareName.Length > 0 && !targets.Any(t => t.Contains(bareName, StringComparison.OrdinalIgnoreCase)))
        {
            targets.Add(bareName);
        }

        return targets;
    }

    public DesktopExecutionResult FocusApp(DesktopAction action, DesktopObservation observation)
    {
        WindowInfo? window = WindowFinder.Find(action.Target, observation);

        // A title that no window has belongs to a browser tab in the background.
        if (action.Target?.WindowTitle is { } title
            && !string.IsNullOrWhiteSpace(title)
            && WindowFinder.FindExact(action.Target, observation) is null
            && (window is null || IsBrowserProcess(window.ProcessName)))
        {
            List<WindowInfo> browserWindows = (window is null
                    ? observation.OpenWindows
                    : observation.OpenWindows.Where(openWindow => openWindow.ProcessName == window.ProcessName))
                .Where(openWindow => IsBrowserProcess(openWindow.ProcessName))
                .ToList();
            return BrowserTabSwitcher.TrySwitch(browserWindows, title)
                ? Success($"switched to {title}.")
                : Fail(action, $"i couldn't find a window or tab called '{title}'.");
        }

        return window is null
            ? FailToFind(action)
            : FocusWindow(window, action.DisplayNumber, observation);
    }

    public DesktopExecutionResult MoveWindowToDisplay(DesktopAction action, DesktopObservation observation)
    {
        WindowInfo? window = WindowFinder.Find(action.Target, observation);
        return window is null ? FailToFind(action) : FocusWindow(window, action.DisplayNumber ?? 1, observation);
    }

    public DesktopExecutionResult MinimizeWindow(DesktopAction action, DesktopObservation observation) =>
        ChangeWindow(action, observation, "minimize", window => WindowActivator.Minimize(window.Handle));

    public DesktopExecutionResult RestoreWindow(DesktopAction action, DesktopObservation observation) =>
        ChangeWindow(action, observation, "restore", window =>
            WindowActivator.Restore(window.Handle) && WindowActivator.BringToFront(window.Handle));

    public DesktopExecutionResult MaximizeWindow(DesktopAction action, DesktopObservation observation) =>
        ChangeWindow(action, observation, "maximize", window =>
            WindowActivator.Maximize(window.Handle) && WindowActivator.BringToFront(window.Handle));

    public DesktopExecutionResult MinimizeAllWindows(DesktopAction action)
    {
        try
        {
            // Asking Windows itself also covers apps that run as administrator.
            dynamic shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", throwOnError: true)!)!;
            shell.MinimizeAll();
            return Success("minimized everything.");
        }
        catch (Exception exception)
        {
            TansyWindowsLogger.LogException("WindowManagementExecutor.MinimizeAllWindows", exception);
            return Fail(action, "i couldn't minimize the windows.");
        }
    }

    public DesktopExecutionResult CloseWindow(DesktopAction action, DesktopObservation observation) =>
        ChangeWindow(action, observation, "close", window => PostMessage(window.Handle, WmClose, IntPtr.Zero, IntPtr.Zero));

    private static DesktopExecutionResult ChangeWindow(
        DesktopAction action,
        DesktopObservation observation,
        string change,
        Func<WindowInfo, bool> tryChange)
    {
        WindowInfo? window = WindowFinder.Find(action.Target, observation);
        if (window is null)
        {
            return FailToFind(action);
        }

        bool hasChanged = tryChange(window);
        TansyWindowsLogger.Log($"WindowManagementExecutor: {change} '{window.Title}' ({window.ProcessName}) = {hasChanged}.");
        return hasChanged
            ? Success($"did {change} {window.Title}.")
            : Fail(action, $"windows didn't {change} '{window.Title}'.");
    }

    private static DesktopExecutionResult FocusWindow(
        WindowInfo window,
        int? targetDisplayNumber,
        DesktopObservation observation)
    {
        if (targetDisplayNumber is int displayNumber)
        {
            if (displayNumber < 1 || displayNumber > observation.ScreenCaptures.Count)
            {
                return Fail(null, $"there is no screen {displayNumber}.");
            }

            CompanionScreenCapture screen = observation.ScreenCaptures[displayNumber - 1];
            WindowActivator.MoveToScreen(window.Handle, new System.Drawing.Rectangle(
                (int)Math.Round(screen.VirtualLeft),
                (int)Math.Round(screen.VirtualTop),
                screen.PixelWidth,
                screen.PixelHeight));
        }

        bool isInFront = WindowActivator.BringToFront(window.Handle);
        TansyWindowsLogger.Log($"WindowManagementExecutor: bring '{window.Title}' ({window.ProcessName}) to the front = {isInFront}.");
        return isInFront
            ? Success($"brought {window.Title} to the front.")
            : Fail(null, $"windows didn't let me bring '{window.Title}' to the front.");
    }

    private static WindowInfo? FindWindowForApp(InstalledApp app, IReadOnlyList<WindowInfo> openWindows)
    {
        string executableName = Path.GetFileNameWithoutExtension(app.ExecutablePath);
        return openWindows.FirstOrDefault(window => window.ProcessName.Equals(executableName, StringComparison.OrdinalIgnoreCase))
            ?? WindowFinder.FindAll(app.DisplayName, openWindows.Where(window => CanBelongTo(app, window)).ToList()).FirstOrDefault();
    }

    // Tells apps with the same name apart, such as the new and the classic Outlook: one comes from
    // the Microsoft Store and the other does not.
    private static bool CanBelongTo(InstalledApp app, WindowInfo window)
    {
        const string AppsFolder = @"shell:AppsFolder\";
        string windowsFolder = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (!app.ExecutablePath.StartsWith(AppsFolder, StringComparison.OrdinalIgnoreCase)
            || window.ExecutablePath.Length == 0
            // Windows shows some Store apps through a program of its own.
            || window.ExecutablePath.StartsWith(windowsFolder, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // Store apps have an id like "Microsoft.OutlookForWindows_8wekyb3d8bbwe!App".
        string appId = app.ExecutablePath[AppsFolder.Length..];
        bool isStoreApp = appId.Contains('!') && appId.Contains('_');
        return isStoreApp
            ? window.ExecutablePath.Contains($@"\WindowsApps\{appId[..appId.IndexOf('_')]}_", StringComparison.OrdinalIgnoreCase)
            : !window.ExecutablePath.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase);
    }

    private static DesktopExecutionResult Success(string message) =>
        new() { WasSuccessful = true, SpokenOutcome = message };

    private static bool IsBrowserProcess(string processName)
    {
        return processName.Contains("brave", StringComparison.OrdinalIgnoreCase)
            || processName.Contains("chrome", StringComparison.OrdinalIgnoreCase)
            || processName.Contains("edge", StringComparison.OrdinalIgnoreCase)
            || processName.Contains("firefox", StringComparison.OrdinalIgnoreCase);
    }

    private static DesktopExecutionResult FailToFind(DesktopAction action) =>
        Fail(action, $"i couldn't find an open window for '{action.Target?.AppName ?? action.Target?.WindowTitle}'.");

    private static DesktopExecutionResult Fail(DesktopAction? action, string message) =>
        new()
        {
            WasSuccessful = false,
            SpokenOutcome = message,
            FailedActionType = action?.ActionType.ToString(),
            FailureReason = message,
            NeedsRepair = true
        };

    private const uint WmClose = 0x0010;

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
}
