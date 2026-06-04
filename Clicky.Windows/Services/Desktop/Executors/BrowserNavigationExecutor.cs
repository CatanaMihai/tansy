using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Clicky.Windows.Contracts;
using Clicky.Windows.Infrastructure;
using Clicky.Windows.Models;
using Clicky.Windows.Models.Desktop;

namespace Clicky.Windows.Services.Desktop.Executors;

public sealed class BrowserNavigationExecutor
{
    private static readonly HttpClient HttpClient = new() { Timeout = TimeSpan.FromSeconds(15) };
    private readonly IWindowInventoryService windowInventoryService;

    public BrowserNavigationExecutor(IWindowInventoryService windowInventoryService)
    {
        this.windowInventoryService = windowInventoryService;
    }

    public DesktopExecutionResult OpenUrl(DesktopAction action, DesktopObservation observation)
    {
        if (LooksLikeUnsafeBrowserScript(action.Url))
        {
            return Fail(action, "i blocked an unsafe browser script navigation and need a direct click plan instead.");
        }

        string url = NormalizeUrl(action.Url ?? "");
        if (string.IsNullOrWhiteSpace(url))
        {
            return Fail(action, "no url was provided.");
        }

        return LaunchUrl(url, action, observation);
    }

    public DesktopExecutionResult BrowserSearch(DesktopAction action, DesktopObservation observation)
    {
        string query = action.Query ?? "";
        if (string.IsNullOrWhiteSpace(query))
        {
            return Fail(action, "no search query was provided.");
        }

        string url = $"https://www.google.com/search?q={Uri.EscapeDataString(query)}";
        return LaunchUrl(url, action, observation);
    }

    public async Task<DesktopExecutionResult> OpenYouTubeVideoAsync(DesktopAction action, DesktopObservation observation, CancellationToken cancellationToken)
    {
        string query = action.Query ?? action.Url ?? "";
        string url;

        if (!string.IsNullOrWhiteSpace(action.Url) && action.Url.Contains("youtube.com", StringComparison.OrdinalIgnoreCase))
        {
            url = action.Url;
        }
        else if (!string.IsNullOrWhiteSpace(query))
        {
            string? firstVideoUrl = await TryResolveFirstYouTubeVideoUrlAsync(query, cancellationToken);
            url = firstVideoUrl ?? $"https://www.youtube.com/results?search_query={Uri.EscapeDataString(query)}";
        }
        else
        {
            url = "https://www.youtube.com";
        }

        return LaunchUrl(url, action, observation);
    }

    public DesktopExecutionResult SwitchBrowserTab(DesktopAction action, DesktopObservation observation)
    {
        WindowInfo? browserWindow = ResolveRunningBrowserWindow(GetPreferredBrowser(action, observation, out _), observation);
        if (browserWindow is null)
        {
            return Fail(action, "i couldn't find a browser window to switch tabs in.");
        }

        if (browserWindow.IsMinimized)
        {
            ShowWindow(browserWindow.Handle, SwRestore);
        }

        SetForegroundWindow(browserWindow.Handle);
        Thread.Sleep(180);

        if (TryClickVisibleCoordinates(action, observation, out int clickX, out int clickY))
        {
            ClickyWindowsLogger.Log($"BrowserNavigationExecutor: switching tab via visible click at {clickX},{clickY}.");
            return Success($"clicked the visible browser tab target in {browserWindow.ProcessName.ToLowerInvariant()}.");
        }

        string tabTitle = action.Target?.ElementName
            ?? action.Target?.WindowTitle
            ?? action.Query
            ?? "";

        if (string.IsNullOrWhiteSpace(tabTitle))
        {
            return Fail(action, "i need a tab title or visible tab target to switch tabs.");
        }

        if (TryBrowserTabSearch(browserWindow, tabTitle))
        {
            ClickyWindowsLogger.Log($"BrowserNavigationExecutor: switched tab via browser tab search for '{tabTitle}'.");
            return Success($"switched to the {tabTitle} tab.");
        }

        return Fail(action, $"i couldn't switch to the {tabTitle} tab.");
    }

    public DesktopExecutionResult ClickVisibleTarget(DesktopAction action, DesktopObservation observation)
    {
        WindowInfo? browserWindow = ResolveRunningBrowserWindow(GetPreferredBrowser(action, observation, out _), observation)
            ?? observation.ForegroundWindow;
        if (browserWindow is null)
        {
            return Fail(action, "i couldn't find the visible app surface to click.");
        }

        if (browserWindow.IsMinimized)
        {
            ShowWindow(browserWindow.Handle, SwRestore);
        }

        SetForegroundWindow(browserWindow.Handle);
        Thread.Sleep(180);

        if (TryClickVisibleCoordinates(action, observation, out int clickX, out int clickY))
        {
            string targetName = action.Target?.ElementName
                ?? action.AppCommandName
                ?? "the visible target";
            ClickyWindowsLogger.Log($"BrowserNavigationExecutor: clicked visible target '{targetName}' at {clickX},{clickY}.");
            return Success($"clicked {targetName}.");
        }

        return Fail(action, "i need visible coordinates before i can click that page target reliably.");
    }

    public DesktopExecutionResult ScrollSurface(DesktopAction action, DesktopObservation observation)
    {
        WindowInfo? targetWindow = ResolveRunningBrowserWindow(GetPreferredBrowser(action, observation, out _), observation)
            ?? observation.ForegroundWindow;
        if (targetWindow is null)
        {
            return Fail(action, "i couldn't find the window to scroll.");
        }

        if (targetWindow.IsMinimized)
        {
            ShowWindow(targetWindow.Handle, SwRestore);
        }

        SetForegroundWindow(targetWindow.Handle);
        Thread.Sleep(120);

        string direction = $"{action.Text} {action.Query} {action.AppCommandName}".ToLowerInvariant();

        try
        {
            if (direction.Contains("top", StringComparison.Ordinal) || direction.Contains("beginning", StringComparison.Ordinal))
            {
                SendKeys.SendWait("^{HOME}");
                ClickyWindowsLogger.Log("BrowserNavigationExecutor: scrolled to top.");
                return Success("scrolled to the top of the page.");
            }

            if (direction.Contains("bottom", StringComparison.Ordinal) || direction.Contains("end", StringComparison.Ordinal))
            {
                SendKeys.SendWait("^{END}");
                ClickyWindowsLogger.Log("BrowserNavigationExecutor: scrolled to bottom.");
                return Success("scrolled to the bottom of the page.");
            }

            if (action.Keys is { Length: > 0 })
            {
                SendKeys.SendWait(string.Concat(action.Keys.Select(ConvertKeyToSendKeysToken)));
                ClickyWindowsLogger.Log($"BrowserNavigationExecutor: scrolled surface using keys {string.Join(", ", action.Keys)}.");
                return Success("scrolled the current page.");
            }

            bool scrollUp = direction.Contains("up", StringComparison.Ordinal);
            string scrollKey = scrollUp ? "{PGUP}" : "{PGDN}";
            SendKeys.SendWait(scrollKey);
            ClickyWindowsLogger.Log($"BrowserNavigationExecutor: scrolled surface {(scrollUp ? "up" : "down")}.");
            return Success($"scrolled {(scrollUp ? "up" : "down")}.");
        }
        catch (Exception exception)
        {
            ClickyWindowsLogger.LogException("BrowserNavigationExecutor.ScrollSurface", exception);
            return Fail(action, "i couldn't scroll the current page.");
        }
    }

    private static DesktopExecutionResult LaunchUrl(string url, DesktopAction action, DesktopObservation observation)
    {
        BrowserInfo? preferredBrowser = GetPreferredBrowser(action, observation, out bool wasExplicitlyNamed);

        try
        {
            // When the user explicitly named a browser (e.g. "open youtube in edge"),
            // launch THAT browser's executable with the URL — opening a new tab in
            // the running instance — rather than hijacking whatever browser window
            // happens to be in the foreground (which previously opened it in Brave).
            if (wasExplicitlyNamed && preferredBrowser is not null && !string.IsNullOrWhiteSpace(preferredBrowser.ExecutablePath))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = preferredBrowser.ExecutablePath,
                    Arguments = url,
                    UseShellExecute = true
                });
                ClickyWindowsLogger.Log($"BrowserNavigationExecutor: opened {url} in explicitly-named {preferredBrowser.Name}.");
                return Success($"opened {url} in {preferredBrowser.Name.ToLowerInvariant()}.");
            }

            WindowInfo? preferredBrowserWindow = ResolveRunningBrowserWindow(preferredBrowser, observation);
            if (preferredBrowserWindow is not null && TryNavigateExistingBrowserWindow(preferredBrowserWindow, url))
            {
                ClickyWindowsLogger.Log($"BrowserNavigationExecutor: navigated existing browser window to {url}.");
                return Success($"navigated {preferredBrowserWindow.ProcessName.ToLowerInvariant()} to {url}.");
            }

            if (preferredBrowser is not null)
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = preferredBrowser.ExecutablePath,
                    Arguments = url,
                    UseShellExecute = true
                });
                ClickyWindowsLogger.Log($"BrowserNavigationExecutor: opened {url} in {preferredBrowser.Name}.");
                return Success($"opened {url} in {preferredBrowser.Name.ToLowerInvariant()}.");
            }

            Process.Start(new ProcessStartInfo
            {
                FileName = url,
                UseShellExecute = true
            });
            ClickyWindowsLogger.Log($"BrowserNavigationExecutor: opened {url} in default browser.");
            return Success($"opened {url} in your default browser.");
        }
        catch (Exception ex)
        {
            ClickyWindowsLogger.LogException("BrowserNavigationExecutor.LaunchUrl", ex);
            return Fail(action, $"i couldn't open the browser. {ex.Message}");
        }
    }

    private static WindowInfo? ResolveRunningBrowserWindow(BrowserInfo? preferredBrowser, DesktopObservation observation)
    {
        if (preferredBrowser is not null)
        {
            string preferredProcessName = Path.GetFileNameWithoutExtension(preferredBrowser.ExecutablePath);
            WindowInfo? preferredWindow = observation.OpenWindows.FirstOrDefault(windowInfo =>
                windowInfo.ProcessName.Contains(preferredProcessName, StringComparison.OrdinalIgnoreCase));
            if (preferredWindow is not null)
            {
                return preferredWindow;
            }
        }

        if (observation.ForegroundWindow is not null
            && observation.BrowserCandidates.Any(browser =>
                observation.ForegroundWindow.ProcessName.Contains(
                    Path.GetFileNameWithoutExtension(browser.ExecutablePath),
                    StringComparison.OrdinalIgnoreCase)))
        {
            return observation.ForegroundWindow;
        }

        return observation.OpenWindows.FirstOrDefault(windowInfo =>
            observation.BrowserCandidates.Any(browser =>
                windowInfo.ProcessName.Contains(
                    Path.GetFileNameWithoutExtension(browser.ExecutablePath),
                    StringComparison.OrdinalIgnoreCase)));
    }

    private static bool TryNavigateExistingBrowserWindow(WindowInfo targetWindow, string url)
    {
        try
        {
            if (targetWindow.IsMinimized)
            {
                ShowWindow(targetWindow.Handle, SwRestore);
            }

            SetForegroundWindow(targetWindow.Handle);
            Thread.Sleep(180);

            System.Windows.Forms.SendKeys.SendWait("^l");
            Thread.Sleep(120);

            string? previousClipboardText = null;
            System.Windows.Application.Current.Dispatcher.Invoke(() =>
            {
                if (System.Windows.Clipboard.ContainsText())
                {
                    previousClipboardText = System.Windows.Clipboard.GetText();
                }

                System.Windows.Clipboard.SetText(url);
            });

            System.Windows.Forms.SendKeys.SendWait("^v");
            Thread.Sleep(120);
            System.Windows.Forms.SendKeys.SendWait("{ENTER}");
            Thread.Sleep(120);

            if (previousClipboardText is not null)
            {
                System.Windows.Application.Current.Dispatcher.Invoke(() =>
                {
                    System.Windows.Clipboard.SetText(previousClipboardText);
                });
            }

            return true;
        }
        catch (Exception exception)
        {
            ClickyWindowsLogger.LogException("BrowserNavigationExecutor.TryNavigateExistingBrowserWindow", exception);
            return false;
        }
    }

    private static bool TryBrowserTabSearch(WindowInfo browserWindow, string tabTitle)
    {
        try
        {
            SetForegroundWindow(browserWindow.Handle);
            Thread.Sleep(120);
            SendKeys.SendWait("^+a");
            Thread.Sleep(180);

            string? previousClipboardText = null;
            System.Windows.Application.Current.Dispatcher.Invoke(() =>
            {
                if (System.Windows.Clipboard.ContainsText())
                {
                    previousClipboardText = System.Windows.Clipboard.GetText();
                }

                System.Windows.Clipboard.SetText(tabTitle);
            });

            SendKeys.SendWait("^v");
            Thread.Sleep(140);
            SendKeys.SendWait("{ENTER}");
            Thread.Sleep(140);

            if (previousClipboardText is not null)
            {
                System.Windows.Application.Current.Dispatcher.Invoke(() =>
                {
                    System.Windows.Clipboard.SetText(previousClipboardText);
                });
            }

            return true;
        }
        catch (Exception exception)
        {
            ClickyWindowsLogger.LogException("BrowserNavigationExecutor.TryBrowserTabSearch", exception);
            return false;
        }
    }

    private static bool TryClickVisibleCoordinates(DesktopAction action, DesktopObservation observation, out int clickX, out int clickY)
    {
        clickX = 0;
        clickY = 0;

        if (action.CoordinateX is not int screenshotX || action.CoordinateY is not int screenshotY)
        {
            return false;
        }

        CompanionScreenCapture? screen = ResolveTargetScreen(action, observation.ScreenCaptures);
        if (screen is null)
        {
            return false;
        }

        int physicalX = ConvertPlannerPixelToPhysicalPixel(screenshotX, screen.PlannerPixelWidth, screen.PixelWidth);
        int physicalY = ConvertPlannerPixelToPhysicalPixel(screenshotY, screen.PlannerPixelHeight, screen.PixelHeight);

        clickX = (int)Math.Round(screen.VirtualLeft) + physicalX;
        clickY = (int)Math.Round(screen.VirtualTop) + physicalY;

        SetCursorPos(clickX, clickY);
        Thread.Sleep(80);
        mouse_event(MouseeventfLeftdown, 0, 0, 0, UIntPtr.Zero);
        mouse_event(MouseeventfLeftup, 0, 0, 0, UIntPtr.Zero);
        return true;
    }

    private static CompanionScreenCapture? ResolveTargetScreen(DesktopAction action, IReadOnlyList<CompanionScreenCapture> screens)
    {
        if (action.CoordinateScreenNumber is int screenNumber)
        {
            if (screenNumber >= 1 && screenNumber <= screens.Count)
            {
                return screens[screenNumber - 1];
            }

            if (screenNumber >= 0 && screenNumber < screens.Count)
            {
                return screens[screenNumber];
            }
        }

        return screens.FirstOrDefault(screen => screen.IsCursorScreen) ?? screens.FirstOrDefault();
    }

    private static int ConvertPlannerPixelToPhysicalPixel(int plannerPixel, int plannerPixelLength, int physicalPixelLength)
    {
        if (plannerPixelLength <= 0 || physicalPixelLength <= 0)
        {
            return plannerPixel;
        }

        int clampedPlannerPixel = Math.Clamp(plannerPixel, 0, Math.Max(0, plannerPixelLength - 1));
        if (plannerPixelLength == physicalPixelLength)
        {
            return clampedPlannerPixel;
        }

        if (plannerPixelLength == 1 || physicalPixelLength == 1)
        {
            return 0;
        }

        double normalizedPosition = (double)clampedPlannerPixel / (plannerPixelLength - 1);
        int physicalPixel = (int)Math.Round(normalizedPosition * (physicalPixelLength - 1));
        return Math.Clamp(physicalPixel, 0, Math.Max(0, physicalPixelLength - 1));
    }

    private static string[] ResolveScrollKeys(DesktopAction action)
    {
        string loweredText = $"{action.Text} {action.Query} {action.AppCommandName}".ToLowerInvariant();
        if (loweredText.Contains("up", StringComparison.Ordinal))
        {
            return ["pageup"];
        }

        return ["pagedown"];
    }

    private static string ConvertKeyToSendKeysToken(string key)
    {
        return key.ToLowerInvariant() switch
        {
            "ctrl" => "^",
            "shift" => "+",
            "alt" => "%",
            "enter" or "return" => "{ENTER}",
            "tab" => "{TAB}",
            "esc" or "escape" => "{ESC}",
            "pagedown" or "page_down" or "pgdn" => "{PGDN}",
            "pageup" or "page_up" or "pgup" => "{PGUP}",
            "space" => " ",
            "down" => "{DOWN}",
            "up" => "{UP}",
            "left" => "{LEFT}",
            "right" => "{RIGHT}",
            "home" => "{HOME}",
            "end" => "{END}",
            _ => key
        };
    }

    private static BrowserInfo? GetPreferredBrowser(DesktopAction action, DesktopObservation observation, out bool wasExplicitlyNamed)
    {
        wasExplicitlyNamed = false;
        string? targetAppName = action.Target?.AppName;

        if (!string.IsNullOrWhiteSpace(targetAppName) && LooksLikeBrowserName(targetAppName))
        {
            string[] tokens = BrowserAliasTokens(Normalize(targetAppName));

            BrowserInfo? named = observation.BrowserCandidates.FirstOrDefault(browser =>
            {
                string nameNorm = Normalize(browser.Name);
                string exeNorm = Normalize(Path.GetFileNameWithoutExtension(browser.ExecutablePath));
                return tokens.Any(token =>
                    nameNorm.Contains(token) || exeNorm.Contains(token) || token.Contains(exeNorm));
            });

            if (named is not null)
            {
                wasExplicitlyNamed = true;
                return named;
            }
        }

        return observation.BrowserCandidates.FirstOrDefault(b => b.IsDefault)
            ?? observation.BrowserCandidates.FirstOrDefault();
    }

    private static string Normalize(string? value) =>
        new(( value ?? "").ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    private static bool LooksLikeBrowserName(string value)
    {
        string norm = Normalize(value);
        return norm.Contains("brave") || norm.Contains("chrome") || norm.Contains("edge")
            || norm.Contains("msedge") || norm.Contains("firefox") || norm.Contains("opera")
            || norm.Contains("vivaldi") || norm.Contains("browser");
    }

    private static string[] BrowserAliasTokens(string normalizedTarget) => normalizedTarget switch
    {
        "msedge" or "edge" or "microsoftedge" => ["edge", "msedge"],
        "chrome" or "googlechrome" => ["chrome"],
        "brave" or "bravebrowser" => ["brave"],
        "firefox" or "mozillafirefox" => ["firefox"],
        "opera" => ["opera"],
        "vivaldi" => ["vivaldi"],
        _ => [normalizedTarget]
    };

    private static string NormalizeUrl(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return "";
        }

        if (LooksLikeUnsafeBrowserScript(raw))
        {
            return "";
        }

        if (raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return raw;
        }

        if (raw.Contains('.') && !raw.Contains(' '))
        {
            return "https://" + raw;
        }

        return $"https://www.google.com/search?q={Uri.EscapeDataString(raw)}";
    }

    private static bool LooksLikeUnsafeBrowserScript(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        return value.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase)
            || value.Contains("document.querySelector", StringComparison.OrdinalIgnoreCase)
            || value.Contains("querySelectorAll", StringComparison.OrdinalIgnoreCase)
            || value.Contains(".click()", StringComparison.OrdinalIgnoreCase);
    }

    private static DesktopExecutionResult Success(string message) =>
        new() { WasSuccessful = true, SpokenOutcome = message };

    private static async Task<string?> TryResolveFirstYouTubeVideoUrlAsync(string query, CancellationToken cancellationToken)
    {
        try
        {
            string searchUrl = $"https://www.youtube.com/results?search_query={Uri.EscapeDataString(query)}";
            string html = await HttpClient.GetStringAsync(searchUrl, cancellationToken);

            Match match = Regex.Match(
                html,
                "\"videoId\":\"(?<videoId>[^\"]{11})\"",
                RegexOptions.IgnoreCase);

            if (!match.Success)
            {
                return null;
            }

            string videoId = match.Groups["videoId"].Value;
            return $"https://www.youtube.com/watch?v={videoId}&autoplay=1";
        }
        catch (Exception exception)
        {
            ClickyWindowsLogger.LogException("BrowserNavigationExecutor.TryResolveFirstYouTubeVideoUrlAsync", exception);
            return null;
        }
    }

    private static DesktopExecutionResult Fail(DesktopAction action, string message) =>
        new()
        {
            WasSuccessful = false,
            SpokenOutcome = message,
            FailedActionType = action.ActionType.ToString(),
            FailureReason = message,
            NeedsRepair = false
        };

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern void mouse_event(uint dwFlags, uint dx, uint dy, uint dwData, UIntPtr dwExtraInfo);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    private const int SwRestore = 9;
    private const uint MouseeventfLeftdown = 0x0002;
    private const uint MouseeventfLeftup = 0x0004;
}
