using System.Windows.Automation;
using Tansy.Windows.Infrastructure;
using Tansy.Windows.Models.Desktop;

namespace Tansy.Windows.Services.Desktop;

// Switches to a browser tab. It selects the tab itself where the browser allows that. The browser's
// own tab search is only the fallback, because it needs the keyboard and the clipboard.
internal static class BrowserTabSwitcher
{
    private static readonly TimeSpan LongestWaitForTab = TimeSpan.FromSeconds(1.5);

    private static readonly string[] TitleEndings =
    [
        " - Brave", " - Google Chrome", " - Chromium", " - Microsoft\u200B Edge", " - Microsoft Edge",
        " - Mozilla Firefox", " - Opera", " - Vivaldi", " - YouTube"
    ];

    public static bool TrySwitch(IReadOnlyList<WindowInfo> browserWindows, string tabTitle)
    {
        string wantedTitle = RemoveEnding(tabTitle);
        foreach (WindowInfo browserWindow in browserWindows)
        {
            if (TrySelectTab(browserWindow, wantedTitle))
            {
                TansyWindowsLogger.Log($"BrowserTabSwitcher: selected the tab '{wantedTitle}' in {browserWindow.ProcessName}.");
                return WindowActivator.BringToFront(browserWindow.Handle);
            }
        }

        return browserWindows.Count > 0 && TrySearchTabs(browserWindows, wantedTitle);
    }

    // Browsers only share their tabs when they have accessibility turned on, so this can miss some.
    public static IReadOnlyList<(string Title, WindowInfo Window)> ListTabs(IReadOnlyList<WindowInfo> windows)
    {
        string[] browsers = ["brave", "chrome", "msedge", "firefox", "opera", "vivaldi"];
        List<(string, WindowInfo)> tabs = [];
        foreach (WindowInfo window in windows.Where(window => browsers.Contains(window.ProcessName.ToLowerInvariant())))
        {
            try
            {
                tabs.AddRange(AutomationElement.FromHandle(window.Handle)
                    .FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem))
                    .Cast<AutomationElement>()
                    .Select(tab => (tab.Current.Name, window)));
            }
            catch (Exception exception)
            {
                TansyWindowsLogger.LogException("BrowserTabSwitcher.ListTabs", exception);
            }
        }
        return tabs;
    }

    private static bool TrySelectTab(WindowInfo browserWindow, string wantedTitle)
    {
        try
        {
            string wanted = WindowFinder.Simplify(wantedTitle);
            if (wanted.Length == 0)
            {
                return false;
            }

            AutomationElement? tab = AutomationElement.FromHandle(browserWindow.Handle)
                .FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem))
                .Cast<AutomationElement>()
                .FirstOrDefault(element => WindowFinder.Simplify(element.Current.Name).Contains(wanted));
            if (tab is null || !tab.TryGetCurrentPattern(SelectionItemPattern.Pattern, out object pattern))
            {
                return false;
            }

            ((SelectionItemPattern)pattern).Select();
            return WindowActivator.WaitUntil(() => HasTitle(browserWindow, wanted), LongestWaitForTab);
        }
        catch (Exception exception)
        {
            TansyWindowsLogger.LogException("BrowserTabSwitcher.TrySelectTab", exception);
            return false;
        }
    }

    private static bool TrySearchTabs(IReadOnlyList<WindowInfo> browserWindows, string wantedTitle)
    {
        IntPtr browser = browserWindows[0].Handle;
        if (!WindowActivator.BringToFront(browser))
        {
            return false;
        }

        string? clipboardBefore = ReplaceClipboardText(wantedTitle);
        try
        {
            // Every key goes to whichever window is in front, so check again before each one.
            bool wasSent = WindowActivator.IsInFront(browser) && KeyboardInput.TryPress("ctrl", "shift", "a");
            Thread.Sleep(300);
            wasSent = wasSent && WindowActivator.IsInFront(browser) && KeyboardInput.TryPress("ctrl", "v");
            Thread.Sleep(300);
            wasSent = wasSent && WindowActivator.IsInFront(browser) && KeyboardInput.TryPress("enter");

            string wanted = WindowFinder.Simplify(wantedTitle);
            bool hasSwitched = wasSent && WindowActivator.WaitUntil(
                () => browserWindows.Any(window => WindowActivator.IsInFront(window.Handle) && HasTitle(window, wanted)),
                LongestWaitForTab);
            if (!hasSwitched && WindowActivator.IsInFront(browser))
            {
                KeyboardInput.TryPress("esc");
            }

            TansyWindowsLogger.Log($"BrowserTabSwitcher: tab search for '{wantedTitle}' {(hasSwitched ? "worked" : "found nothing")}.");
            return hasSwitched;
        }
        finally
        {
            if (clipboardBefore is not null)
            {
                ReplaceClipboardText(clipboardBefore);
            }
        }
    }

    private static bool HasTitle(WindowInfo window, string wanted) =>
        WindowFinder.Simplify(WindowInventoryService.GetTitle(window.Handle)).Contains(wanted);

    private static string RemoveEnding(string tabTitle)
    {
        string title = tabTitle.Trim();
        foreach (string ending in TitleEndings)
        {
            if (title.Length > ending.Length + 2 && title.EndsWith(ending, StringComparison.OrdinalIgnoreCase))
            {
                title = title[..^ending.Length].Trim();
            }
        }

        return title;
    }

    // Returns the text that was there before.
    private static string? ReplaceClipboardText(string text) =>
        System.Windows.Application.Current.Dispatcher.Invoke(() =>
        {
            string? textBefore = System.Windows.Clipboard.ContainsText() ? System.Windows.Clipboard.GetText() : null;
            System.Windows.Clipboard.SetText(text);
            return textBefore;
        });
}
