using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Clicky.Windows.Contracts;
using Clicky.Windows.Infrastructure;
using Clicky.Windows.Models;
using Clicky.Windows.Models.Desktop;

namespace Clicky.Windows.Services.Desktop.Executors;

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

        // Search the FULL installed-app catalog (not just the pre-filtered
        // observation list) so any installed app can be resolved.
        InstalledApp? installedApp = await ResolveAppAsync(appName, observation, cancellationToken);

        // If it's already open, just focus it.
        if (installedApp is not null)
        {
            WindowInfo? existing = FindWindowForApp(installedApp, observation.OpenWindows);
            if (existing is not null)
            {
                return FocusWindow(existing, action.DisplayNumber, observation);
            }
        }
        else
        {
            // Even with no catalog entry, the window might already be open.
            WindowInfo? openWindow = observation.OpenWindows.FirstOrDefault(w =>
                w.ProcessName.Contains(appName, StringComparison.OrdinalIgnoreCase)
                || w.Title.Contains(appName, StringComparison.OrdinalIgnoreCase));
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

                ClickyWindowsLogger.Log($"WindowManagementExecutor: launched {displayName} via '{target}'.");
                return Success($"opened {displayName}{locationPart}.");
            }
            catch (Exception ex)
            {
                ClickyWindowsLogger.Log($"WindowManagementExecutor: launch attempt '{target}' for {displayName} failed: {ex.Message}");
            }
        }

        return Fail(action, $"i couldn't launch {displayName} — it may not be installed.");
    }

    private async Task<InstalledApp?> ResolveAppAsync(
        string appName,
        DesktopObservation observation,
        CancellationToken cancellationToken)
    {
        // 1) Try the pre-matched observation list (fast path).
        InstalledApp? match = observation.InstalledAppMatches.FirstOrDefault(a => MatchesAppName(a, appName));
        if (match is not null)
        {
            return match;
        }

        // 2) Fall back to a full fuzzy search of every installed app.
        try
        {
            IReadOnlyList<InstalledApp> matches = await installedAppCatalogService.FindMatchingAppsAsync(appName, cancellationToken);
            return matches.FirstOrDefault();
        }
        catch (Exception ex)
        {
            ClickyWindowsLogger.LogException("WindowManagementExecutor.ResolveAppAsync", ex);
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
        string appName = action.Target?.AppName ?? action.Target?.WindowTitle ?? "";

        WindowInfo? window = observation.OpenWindows
            .FirstOrDefault(w => w.ProcessName.Contains(appName, StringComparison.OrdinalIgnoreCase)
                || w.Title.Contains(appName, StringComparison.OrdinalIgnoreCase));

        if (window is null)
        {
            return new DesktopExecutionResult
            {
                WasSuccessful = false,
                SpokenOutcome = $"i couldn't find an open window for '{appName}'.",
                FailedActionType = action.ActionType.ToString(),
                FailureReason = "no matching window found",
                NeedsRepair = true
            };
        }

        // When a specific tab is requested in a Chromium browser, always use the
        // tab-search switch — background tabs are not separate windows, so plain
        // window focus can never reach them. Only skip this when the requested
        // title is effectively just the browser/app name (a whole-window focus).
        if (IsBrowserProcess(window.ProcessName)
            && !string.IsNullOrWhiteSpace(action.Target?.WindowTitle)
            && !IsJustBrowserName(action.Target!.WindowTitle!))
        {
            return FocusBrowserTab(window, action.Target.WindowTitle!, action);
        }

        return FocusWindow(window, action.DisplayNumber, observation);
    }

    public DesktopExecutionResult MoveWindowToDisplay(DesktopAction action, DesktopObservation observation)
    {
        int displayNumber = action.DisplayNumber ?? 1;
        string appName = action.Target?.AppName ?? action.Target?.WindowTitle ?? "";

        WindowInfo? window = observation.OpenWindows
            .FirstOrDefault(w => w.ProcessName.Contains(appName, StringComparison.OrdinalIgnoreCase)
                || w.Title.Contains(appName, StringComparison.OrdinalIgnoreCase));

        if (window is null)
        {
            return Fail(action, $"i couldn't find an open window for '{appName}'.");
        }

        return FocusWindow(window, displayNumber, observation);
    }

    public DesktopExecutionResult MinimizeWindow(DesktopAction action, DesktopObservation observation)
    {
        WindowInfo? window = FindTargetWindow(action, observation);
        if (window is null)
        {
            return Fail(action, "i couldn't find the target window to minimize.");
        }

        ShowWindow(window.Handle, SwMinimize);
        return Success($"minimized {window.Title.ToLowerInvariant()}.");
    }

    public DesktopExecutionResult RestoreWindow(DesktopAction action, DesktopObservation observation)
    {
        WindowInfo? window = FindTargetWindow(action, observation);
        if (window is null)
        {
            return Fail(action, "i couldn't find the target window to restore.");
        }

        ShowWindow(window.Handle, SwRestore);
        SetForegroundWindow(window.Handle);
        return Success($"restored {window.Title.ToLowerInvariant()}.");
    }

    public DesktopExecutionResult MaximizeWindow(DesktopAction action, DesktopObservation observation)
    {
        WindowInfo? window = FindTargetWindow(action, observation);
        if (window is null)
        {
            return Fail(action, "i couldn't find the target window to maximize.");
        }

        ShowWindow(window.Handle, SwMaximize);
        SetForegroundWindow(window.Handle);
        return Success($"maximized {window.Title.ToLowerInvariant()}.");
    }

    public DesktopExecutionResult CloseWindow(DesktopAction action, DesktopObservation observation)
    {
        WindowInfo? window = FindTargetWindow(action, observation);
        if (window is null)
        {
            return Fail(action, "i couldn't find the target window to close.");
        }

        PostMessage(window.Handle, WmClose, IntPtr.Zero, IntPtr.Zero);
        ClickyWindowsLogger.Log($"WindowManagementExecutor: sent WM_CLOSE to {window.Title}.");
        return Success($"closed {window.Title.ToLowerInvariant()}.");
    }

    private DesktopExecutionResult FocusWindow(
        WindowInfo window,
        int? targetDisplayNumber,
        DesktopObservation observation)
    {
        if (window.IsMinimized)
        {
            ShowWindow(window.Handle, SwRestore);
        }

        if (targetDisplayNumber.HasValue)
        {
            MoveWindowToScreen(window, targetDisplayNumber.Value, observation.ScreenCaptures);
        }

        bool success = SetForegroundWindow(window.Handle);
        if (success)
        {
            string locationPart = targetDisplayNumber.HasValue
                ? $" on screen {targetDisplayNumber.Value}"
                : "";
            return Success($"brought {window.ProcessName.ToLowerInvariant()} to the foreground{locationPart}.");
        }

        return Fail(null, $"couldn't bring {window.ProcessName.ToLowerInvariant()} to the foreground.");
    }

    private DesktopExecutionResult FocusBrowserTab(WindowInfo browserWindow, string tabTitle, DesktopAction action)
    {
        // Search a distinctive part of the tab title — strip the trailing
        // " - <Browser>" suffix so Chromium's tab-search matches it.
        string searchTerm = CleanTabSearchTerm(tabTitle);

        try
        {
            if (browserWindow.IsMinimized)
            {
                ShowWindow(browserWindow.Handle, SwRestore);
            }

            SetForegroundWindow(browserWindow.Handle);
            Thread.Sleep(220);

            string? previousClipboardText = null;
            System.Windows.Application.Current.Dispatcher.Invoke(() =>
            {
                if (System.Windows.Clipboard.ContainsText())
                {
                    previousClipboardText = System.Windows.Clipboard.GetText();
                }

                System.Windows.Clipboard.SetText(searchTerm);
            });

            // Ctrl+Shift+A opens Chromium's "Search tabs" across ALL open tabs
            // (including background tabs in other tab groups), then we paste the
            // term and pick the top match.
            System.Windows.Forms.SendKeys.SendWait("^+a");
            Thread.Sleep(260);
            System.Windows.Forms.SendKeys.SendWait("^a");
            Thread.Sleep(90);
            System.Windows.Forms.SendKeys.SendWait("^v");
            Thread.Sleep(260);
            System.Windows.Forms.SendKeys.SendWait("{ENTER}");

            if (previousClipboardText is not null)
            {
                System.Windows.Application.Current.Dispatcher.Invoke(() =>
                {
                    System.Windows.Clipboard.SetText(previousClipboardText);
                });
            }

            ClickyWindowsLogger.Log($"WindowManagementExecutor: tab-search switch to '{searchTerm}' in {browserWindow.ProcessName}.");
            return Success($"switched to the {searchTerm.ToLowerInvariant()} tab.");
        }
        catch (Exception exception)
        {
            ClickyWindowsLogger.LogException("WindowManagementExecutor.FocusBrowserTab", exception);
            return Fail(action, $"i couldn't switch to the {searchTerm.ToLowerInvariant()} tab.");
        }
    }

    private static string CleanTabSearchTerm(string tabTitle)
    {
        string cleaned = tabTitle.Trim();

        string[] browserSuffixes =
        [
            " - Brave", " - Google Chrome", " - Chromium", " - Microsoft​ Edge",
            " - Microsoft Edge", " - Mozilla Firefox", " - Opera", " - Vivaldi"
        ];

        foreach (string suffix in browserSuffixes)
        {
            if (cleaned.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                cleaned = cleaned[..^suffix.Length].Trim();
            }
        }

        // Also drop a trailing " - YouTube" so the search matches the video title,
        // but keep it if that's all there is.
        if (cleaned.EndsWith(" - YouTube", StringComparison.OrdinalIgnoreCase) && cleaned.Length > " - YouTube".Length + 2)
        {
            cleaned = cleaned[..^" - YouTube".Length].Trim();
        }

        return string.IsNullOrWhiteSpace(cleaned) ? tabTitle.Trim() : cleaned;
    }

    private static bool IsJustBrowserName(string windowTitle)
    {
        string normalized = windowTitle.Trim().ToLowerInvariant();
        return normalized is "brave" or "google chrome" or "chrome" or "microsoft edge"
            or "edge" or "msedge" or "firefox" or "mozilla firefox" or "opera" or "vivaldi" or "browser";
    }

    private static void MoveWindowToScreen(
        WindowInfo window,
        int targetScreenNumber,
        IReadOnlyList<CompanionScreenCapture> screens)
    {
        if (targetScreenNumber < 1 || targetScreenNumber > screens.Count)
        {
            return;
        }

        CompanionScreenCapture targetScreen = screens[targetScreenNumber - 1];
        int windowWidth = Math.Max(window.Width, 800);
        int windowHeight = Math.Max(window.Height, 600);

        int targetLeft = (int)Math.Round(targetScreen.VirtualLeft + Math.Max(0, (targetScreen.PixelWidth - windowWidth) / 2.0));
        int targetTop = (int)Math.Round(targetScreen.VirtualTop + Math.Max(0, (targetScreen.PixelHeight - windowHeight) / 2.0));

        MoveWindow(window.Handle, targetLeft, targetTop, windowWidth, windowHeight, true);
    }

    private static WindowInfo? FindTargetWindow(DesktopAction action, DesktopObservation observation)
    {
        string appName = action.Target?.AppName ?? action.Target?.WindowTitle ?? action.Target?.ProcessName ?? "";
        if (string.IsNullOrWhiteSpace(appName))
        {
            return observation.ForegroundWindow;
        }

        return observation.OpenWindows.FirstOrDefault(w =>
            w.ProcessName.Contains(appName, StringComparison.OrdinalIgnoreCase)
            || w.Title.Contains(appName, StringComparison.OrdinalIgnoreCase));
    }

    private static WindowInfo? FindWindowForApp(InstalledApp app, IReadOnlyList<WindowInfo> openWindows)
    {
        string exeBaseName = Path.GetFileNameWithoutExtension(app.ExecutablePath).ToLowerInvariant();
        return openWindows.FirstOrDefault(w =>
            w.ProcessName.ToLowerInvariant() == exeBaseName
            || w.Title.Contains(app.DisplayName, StringComparison.OrdinalIgnoreCase));
    }

    private static bool MatchesAppName(InstalledApp app, string query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return false;
        }

        string q = query.Trim().ToLowerInvariant();
        return app.DisplayName.ToLowerInvariant().Contains(q)
            || app.Aliases.Any(a => a.Contains(q) || q.Contains(a));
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

    private static DesktopExecutionResult Fail(DesktopAction? action, string message) =>
        new()
        {
            WasSuccessful = false,
            SpokenOutcome = message,
            FailedActionType = action?.ActionType.ToString(),
            FailureReason = message,
            NeedsRepair = true
        };

    private const int SwMinimize = 6;
    private const int SwMaximize = 3;
    private const int SwRestore = 9;
    private const uint WmClose = 0x0010;

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool MoveWindow(IntPtr hWnd, int x, int y, int width, int height, bool repaint);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
}
