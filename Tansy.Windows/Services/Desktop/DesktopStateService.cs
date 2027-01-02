using System.Diagnostics;
using System.IO;
using Tansy.Windows.Contracts;
using Tansy.Windows.Infrastructure;
using Tansy.Windows.Models;
using Tansy.Windows.Models.Desktop;
using Tansy.Windows.Models.Memory;
using Microsoft.Win32;

namespace Tansy.Windows.Services.Desktop;

public sealed class DesktopStateService : IDesktopStateService
{
    private readonly IWindowInventoryService windowInventoryService;
    private readonly IInstalledAppCatalogService installedAppCatalogService;
    private readonly IMediaSessionService mediaSessionService;
    private readonly ISystemControlService systemControlService;
    private readonly IUiAutomationService uiAutomationService;
    private readonly ILightService? lightService;
    private readonly ITvService? tvService;

    public DesktopStateService(
        IWindowInventoryService windowInventoryService,
        IInstalledAppCatalogService installedAppCatalogService,
        IMediaSessionService mediaSessionService,
        ISystemControlService systemControlService,
        IUiAutomationService uiAutomationService,
        ILightService? lightService = null,
        ITvService? tvService = null)
    {
        this.windowInventoryService = windowInventoryService;
        this.installedAppCatalogService = installedAppCatalogService;
        this.mediaSessionService = mediaSessionService;
        this.systemControlService = systemControlService;
        this.uiAutomationService = uiAutomationService;
        this.lightService = lightService;
        this.tvService = tvService;
    }

    public async Task<DesktopObservation> CaptureObservationAsync(
        IReadOnlyList<string> likelyMentionedApps,
        IReadOnlyList<CompanionScreenCapture> screenCaptures,
        TaskMemory taskMemory,
        string previousExecutionSummary,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<WindowInfo> openWindows = windowInventoryService.GetOpenWindows();
        WindowInfo? foregroundWindow = windowInventoryService.GetForegroundWindow();

        Task<List<InstalledApp>> installedAppMatchesTask = FindInstalledAppMatchesAsync(likelyMentionedApps, cancellationToken);
        Task<IReadOnlyList<MediaSessionInfo>> mediaSessionsTask = mediaSessionService.GetActiveSessionsAsync(cancellationToken);
        Task<SystemVolumeInfo> volumeTask = Task.Run(systemControlService.GetCurrentVolume, cancellationToken);
        Task<IReadOnlyList<BrowserInfo>> browsersTask = Task.Run<IReadOnlyList<BrowserInfo>>(BuildBrowserCandidates, cancellationToken);

        // Slow pages can use up the time limit of each of these, so none waits for another.
        Task<WindowUiSummary?> activeWindowUiSummaryTask = foregroundWindow is null
            ? Task.FromResult<WindowUiSummary?>(null)
            : CaptureQuicklyAsync(() => uiAutomationService.CaptureWindowSummary(foregroundWindow), cancellationToken);
        Task<BrowserPageSnapshot?> browserPageTask = foregroundWindow is not null && IsBrowserProcess(foregroundWindow.ProcessName)
            ? CaptureQuicklyAsync(() => uiAutomationService.CaptureBrowserPageSnapshot(foregroundWindow), cancellationToken)
            : Task.FromResult<BrowserPageSnapshot?>(null);

        WindowInfo? targetWindow = ResolveTargetWindow(openWindows, foregroundWindow, likelyMentionedApps, taskMemory);
        Task<WindowUiSummary?> targetWindowUiSummaryTask = targetWindow is null || targetWindow.Handle == foregroundWindow?.Handle
            ? activeWindowUiSummaryTask
            : CaptureQuicklyAsync(() => uiAutomationService.CaptureWindowSummary(targetWindow), cancellationToken);

        await Task.WhenAll(installedAppMatchesTask, mediaSessionsTask, volumeTask, browsersTask, activeWindowUiSummaryTask, targetWindowUiSummaryTask, browserPageTask);
        WindowUiSummary? activeWindowUiSummary = activeWindowUiSummaryTask.Result;
        WindowUiSummary? targetWindowUiSummary = targetWindowUiSummaryTask.Result;

        return new DesktopObservation
        {
            OpenWindows = openWindows,
            ForegroundWindow = foregroundWindow,
            InstalledAppMatches = installedAppMatchesTask.Result,
            ActiveMediaSessions = mediaSessionsTask.Result,
            SystemVolume = volumeTask.Result,
            BrowserCandidates = browsersTask.Result,
            ScreenCaptures = screenCaptures,
            TaskMemory = taskMemory,
            PreviousExecutionSummary = previousExecutionSummary,
            DisplayCount = screenCaptures.Count,
            ActiveWindowUiSummary = activeWindowUiSummary,
            TargetWindowUiSummary = targetWindowUiSummary,
            KnownWorkflowStates = targetWindowUiSummary?.KnownWorkflowStates
                ?? activeWindowUiSummary?.KnownWorkflowStates
                ?? [],
            BrowserPage = browserPageTask.Result,
            HasLightsConnected = lightService?.IsConnected == true,
            LightNames = lightService?.LightNames ?? [],
            TvName = tvService?.TvName ?? "",
            TvAppNames = tvService?.AppNames ?? [],
            InstalledMusicApps = await FindInstalledMusicAppsAsync(cancellationToken)
        };
    }

    // Large web pages can take seconds to list every control. The screenshot already shows them,
    // so a slow page is skipped instead of keeping the user waiting.
    private static async Task<T?> CaptureQuicklyAsync<T>(Func<T?> capture, CancellationToken cancellationToken)
        where T : class
    {
        Task<T?> captureTask = Task.Run(capture, cancellationToken);
        await Task.WhenAny(captureTask, Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken));
        cancellationToken.ThrowIfCancellationRequested();
        return captureTask.IsCompletedSuccessfully ? captureTask.Result : null;
    }

    private async Task<IReadOnlyList<string>> FindInstalledMusicAppsAsync(CancellationToken cancellationToken)
    {
        string[] musicAppNames = ["Apple Music", "Spotify", "YouTube Music", "TIDAL", "Deezer", "Amazon Music"];
        IReadOnlyList<InstalledApp> installedApps = await installedAppCatalogService.GetAllInstalledAppsAsync(cancellationToken);
        return musicAppNames
            .Where(name => installedApps.Any(app => app.DisplayName.Equals(name, StringComparison.OrdinalIgnoreCase)))
            .ToList();
    }

    private async Task<List<InstalledApp>> FindInstalledAppMatchesAsync(
        IReadOnlyList<string> likelyMentionedApps,
        CancellationToken cancellationToken)
    {
        List<InstalledApp> installedAppMatches = [];
        foreach (string appQuery in likelyMentionedApps)
        {
            IReadOnlyList<InstalledApp> matches = await installedAppCatalogService.FindMatchingAppsAsync(appQuery, cancellationToken);
            foreach (InstalledApp match in matches)
            {
                if (!installedAppMatches.Any(installedApp =>
                        string.Equals(installedApp.DisplayName, match.DisplayName, StringComparison.OrdinalIgnoreCase)))
                {
                    installedAppMatches.Add(match);
                }
            }
        }

        return installedAppMatches;
    }

    private static WindowInfo? ResolveTargetWindow(
        IReadOnlyList<WindowInfo> openWindows,
        WindowInfo? foregroundWindow,
        IReadOnlyList<string> likelyMentionedApps,
        TaskMemory taskMemory)
    {
        foreach (string candidateName in likelyMentionedApps
                     .Append(taskMemory.ActiveAppName)
                     .Append(taskMemory.ActiveWindowTitle)
                     .Where(candidateName => !string.IsNullOrWhiteSpace(candidateName)))
        {
            WindowInfo? matchedWindow = openWindows.FirstOrDefault(windowInfo =>
                windowInfo.ProcessName.Contains(candidateName, StringComparison.OrdinalIgnoreCase)
                || windowInfo.Title.Contains(candidateName, StringComparison.OrdinalIgnoreCase));

            if (matchedWindow is not null)
            {
                return matchedWindow;
            }
        }

        return foregroundWindow;
    }

    private static bool IsBrowserProcess(string processName)
    {
        string lower = processName.ToLowerInvariant();
        return lower.Contains("chrome") || lower.Contains("msedge") || lower.Contains("edge")
            || lower.Contains("brave") || lower.Contains("firefox") || lower.Contains("opera")
            || lower.Contains("vivaldi");
    }

    private static IReadOnlyList<BrowserInfo> BuildBrowserCandidates()
    {
        string defaultBrowserName = GetDefaultBrowserName();
        List<BrowserInfo> browsers = [];

        (string Name, string[] Paths)[] knownBrowsers =
        [
            ("Brave Browser", [
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"BraveSoftware\Brave-Browser\Application\brave.exe"),
                @"C:\Program Files\BraveSoftware\Brave-Browser\Application\brave.exe",
            ]),
            ("Google Chrome", [
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Google\Chrome\Application\chrome.exe"),
                @"C:\Program Files\Google\Chrome\Application\chrome.exe",
            ]),
            ("Microsoft Edge", [
                @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
                @"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
            ]),
            ("Firefox", [
                @"C:\Program Files\Mozilla Firefox\firefox.exe",
                @"C:\Program Files (x86)\Mozilla Firefox\firefox.exe",
            ]),
        ];

        HashSet<string> runningProcessNames = new(
            Process.GetProcesses().Select(p => p.ProcessName.ToLowerInvariant()),
            StringComparer.OrdinalIgnoreCase);

        foreach ((string name, string[] paths) in knownBrowsers)
        {
            string? exePath = paths.FirstOrDefault(File.Exists);
            if (exePath is null)
            {
                continue;
            }

            string processName = Path.GetFileNameWithoutExtension(exePath).ToLowerInvariant();
            browsers.Add(new BrowserInfo
            {
                Name = name,
                ExecutablePath = exePath,
                IsDefault = string.Equals(defaultBrowserName, name, StringComparison.OrdinalIgnoreCase)
                    || defaultBrowserName.Contains(processName, StringComparison.OrdinalIgnoreCase),
                IsRunning = runningProcessNames.Contains(processName)
            });
        }

        return browsers;
    }

    private static string GetDefaultBrowserName()
    {
        try
        {
            using RegistryKey? userChoiceKey = Registry.CurrentUser.OpenSubKey(
                @"SOFTWARE\Microsoft\Windows\Shell\Associations\UrlAssociations\https\UserChoice");
            string? progId = userChoiceKey?.GetValue("ProgId") as string;
            if (progId is null)
            {
                return "";
            }

            if (progId.Contains("Chrome", StringComparison.OrdinalIgnoreCase))
            {
                return "Google Chrome";
            }

            if (progId.Contains("Brave", StringComparison.OrdinalIgnoreCase))
            {
                return "Brave Browser";
            }

            if (progId.Contains("Edge", StringComparison.OrdinalIgnoreCase) || progId.Contains("MSEdge", StringComparison.OrdinalIgnoreCase))
            {
                return "Microsoft Edge";
            }

            if (progId.Contains("Firefox", StringComparison.OrdinalIgnoreCase))
            {
                return "Firefox";
            }

            return progId;
        }
        catch
        {
            return "";
        }
    }
}
