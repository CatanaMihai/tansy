using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Clicky.Windows.Contracts;
using Clicky.Windows.Infrastructure;
using Clicky.Windows.Models;

namespace Clicky.Windows.Services.Automation;

public sealed class WindowsAutomationService : IWindowsAutomationService
{
    private static readonly string[] BraveProcessNames = ["brave", "brave.exe"];
    private static readonly string[] ChromeProcessNames = ["chrome", "chrome.exe"];
    private static readonly string[] EdgeProcessNames = ["msedge", "msedge.exe"];
    private static readonly string[] NotepadProcessNames = ["notepad", "notepad.exe"];

    public Task<WindowsAutomationResult> TryExecuteAsync(
        string userRequest,
        IReadOnlyList<CompanionScreenCapture> availableScreens,
        CancellationToken cancellationToken)
    {
        string normalizedUserRequest = userRequest.Trim().ToLowerInvariant();
        int? targetScreenNumber = ParseTargetScreenNumber(normalizedUserRequest, availableScreens.Count);

        if (string.IsNullOrWhiteSpace(normalizedUserRequest))
        {
            return Task.FromResult(new WindowsAutomationResult
            {
                WasHandled = false,
                WasSuccessful = false,
                SpokenResponse = ""
            });
        }

        if (LooksLikeOpenRequest(normalizedUserRequest, "brave")
            || LooksLikeOpenRequest(normalizedUserRequest, "browser"))
        {
            return Task.FromResult(OpenOrFocusApplication(
                displayName: "Brave",
                executableCandidates: BraveProcessNames,
                targetScreenNumber: targetScreenNumber,
                availableScreens: availableScreens,
                executableLaunchPaths:
                [
                    @"C:\Program Files\BraveSoftware\Brave-Browser\Application\brave.exe",
                    @"C:\Program Files (x86)\BraveSoftware\Brave-Browser\Application\brave.exe",
                    Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        @"BraveSoftware\Brave-Browser\Application\brave.exe"),
                    "brave.exe"
                ]));
        }

        if (LooksLikeFocusRequest(normalizedUserRequest, "brave")
            || LooksLikeFocusRequest(normalizedUserRequest, "browser"))
        {
            return Task.FromResult(FocusApplicationWindow("Brave", BraveProcessNames, targetScreenNumber, availableScreens));
        }

        if (LooksLikeOpenRequest(normalizedUserRequest, "chrome"))
        {
            return Task.FromResult(OpenOrFocusApplication(
                displayName: "Chrome",
                executableCandidates: ChromeProcessNames,
                targetScreenNumber: targetScreenNumber,
                availableScreens: availableScreens,
                executableLaunchPaths:
                [
                    @"C:\Program Files\Google\Chrome\Application\chrome.exe",
                    @"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe",
                    Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        @"Google\Chrome\Application\chrome.exe"),
                    "chrome.exe"
                ]));
        }

        if (LooksLikeFocusRequest(normalizedUserRequest, "chrome"))
        {
            return Task.FromResult(FocusApplicationWindow("Chrome", ChromeProcessNames, targetScreenNumber, availableScreens));
        }

        if (LooksLikeOpenRequest(normalizedUserRequest, "edge"))
        {
            return Task.FromResult(OpenOrFocusApplication(
                displayName: "Edge",
                executableCandidates: EdgeProcessNames,
                targetScreenNumber: targetScreenNumber,
                availableScreens: availableScreens,
                executableLaunchPaths:
                [
                    @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
                    @"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
                    "msedge.exe"
                ]));
        }

        if (LooksLikeFocusRequest(normalizedUserRequest, "edge"))
        {
            return Task.FromResult(FocusApplicationWindow("Edge", EdgeProcessNames, targetScreenNumber, availableScreens));
        }

        if (LooksLikeOpenRequest(normalizedUserRequest, "notepad")
            || LooksLikeOpenRequest(normalizedUserRequest, "note pad"))
        {
            return Task.FromResult(OpenOrFocusApplication(
                displayName: "Notepad",
                executableCandidates: NotepadProcessNames,
                targetScreenNumber: targetScreenNumber,
                availableScreens: availableScreens,
                executableLaunchPaths:
                [
                    "notepad.exe"
                ]));
        }

        if (LooksLikeFocusRequest(normalizedUserRequest, "notepad")
            || LooksLikeFocusRequest(normalizedUserRequest, "note pad"))
        {
            return Task.FromResult(FocusApplicationWindow("Notepad", NotepadProcessNames, targetScreenNumber, availableScreens));
        }

        return Task.FromResult(new WindowsAutomationResult
        {
            WasHandled = false,
            WasSuccessful = false,
            SpokenResponse = ""
        });
    }

    private static bool LooksLikeOpenRequest(string normalizedUserRequest, string appName)
    {
        return normalizedUserRequest.Contains(appName)
            && (normalizedUserRequest.Contains("open")
                || normalizedUserRequest.Contains("launch")
                || normalizedUserRequest.Contains("start"));
    }

    private static bool LooksLikeFocusRequest(string normalizedUserRequest, string appName)
    {
        return normalizedUserRequest.Contains(appName)
            && (normalizedUserRequest.Contains("foreground")
                || normalizedUserRequest.Contains("focus")
                || normalizedUserRequest.Contains("bring")
                || normalizedUserRequest.Contains("switch to")
                || normalizedUserRequest.Contains("show"));
    }

    private static WindowsAutomationResult OpenOrFocusApplication(
        string displayName,
        IReadOnlyList<string> executableCandidates,
        int? targetScreenNumber,
        IReadOnlyList<CompanionScreenCapture> availableScreens,
        IReadOnlyList<string> executableLaunchPaths)
    {
        WindowsAutomationResult focusExistingWindowResult = FocusApplicationWindow(displayName, executableCandidates, targetScreenNumber, availableScreens);
        if (focusExistingWindowResult.WasSuccessful)
        {
            return focusExistingWindowResult;
        }

        foreach (string executableLaunchPath in executableLaunchPaths)
        {
            try
            {
                if (Path.IsPathRooted(executableLaunchPath) && !File.Exists(executableLaunchPath))
                {
                    continue;
                }

                Process.Start(new ProcessStartInfo
                {
                    FileName = executableLaunchPath,
                    UseShellExecute = true
                });

                if (targetScreenNumber.HasValue)
                {
                    Thread.Sleep(500);
                    _ = FocusApplicationWindow(displayName, executableCandidates, targetScreenNumber, availableScreens);
                }

                ClickyWindowsLogger.Log($"WindowsAutomationService: launched {displayName} using '{executableLaunchPath}'.");
                return new WindowsAutomationResult
                {
                    WasHandled = true,
                    WasSuccessful = true,
                    SpokenResponse = targetScreenNumber.HasValue
                        ? $"opened {displayName.ToLowerInvariant()} on screen {targetScreenNumber.Value}."
                        : $"opened {displayName.ToLowerInvariant()} for you."
                };
            }
            catch (Exception exception)
            {
                ClickyWindowsLogger.LogException($"WindowsAutomationService.OpenOrFocusApplication({displayName}, {executableLaunchPath})", exception);
            }
        }

        return new WindowsAutomationResult
        {
            WasHandled = true,
            WasSuccessful = false,
            SpokenResponse = $"i couldn't open {displayName.ToLowerInvariant()} automatically."
        };
    }

    private static WindowsAutomationResult FocusApplicationWindow(
        string displayName,
        IReadOnlyList<string> executableCandidates,
        int? targetScreenNumber,
        IReadOnlyList<CompanionScreenCapture> availableScreens)
    {
        foreach (Process process in Process.GetProcesses())
        {
            try
            {
                if (!executableCandidates.Any(candidate =>
                        string.Equals(process.ProcessName, Path.GetFileNameWithoutExtension(candidate), StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                IntPtr windowHandle = FindBestTopLevelWindowForProcess(process.Id);
                if (windowHandle == IntPtr.Zero)
                {
                    continue;
                }

                if (IsIconic(windowHandle))
                {
                    ShowWindow(windowHandle, SwRestore);
                }

                if (targetScreenNumber.HasValue)
                {
                    MoveWindowToTargetScreen(windowHandle, targetScreenNumber.Value, availableScreens);
                }

                bool foregroundSucceeded = SetForegroundWindow(windowHandle);
                if (foregroundSucceeded)
                {
                    ClickyWindowsLogger.Log($"WindowsAutomationService: focused {displayName} window for process {process.ProcessName}.");
                    return new WindowsAutomationResult
                    {
                        WasHandled = true,
                        WasSuccessful = true,
                        SpokenResponse = targetScreenNumber.HasValue
                            ? $"moved {displayName.ToLowerInvariant()} to screen {targetScreenNumber.Value} and brought it to the foreground."
                            : $"brought {displayName.ToLowerInvariant()} to the foreground."
                    };
                }
            }
            catch (Exception exception)
            {
                ClickyWindowsLogger.LogException($"WindowsAutomationService.FocusApplicationWindow({displayName})", exception);
            }
        }

        return new WindowsAutomationResult
        {
            WasHandled = true,
            WasSuccessful = false,
            SpokenResponse = $"i couldn't find an open {displayName.ToLowerInvariant()} window."
        };
    }

    private static void MoveWindowToTargetScreen(
        IntPtr windowHandle,
        int targetScreenNumber,
        IReadOnlyList<CompanionScreenCapture> availableScreens)
    {
        if (targetScreenNumber < 1 || targetScreenNumber > availableScreens.Count)
        {
            return;
        }

        CompanionScreenCapture targetScreen = availableScreens[targetScreenNumber - 1];
        if (!GetWindowRect(windowHandle, out Rect currentWindowRect))
        {
            return;
        }

        int windowWidth = currentWindowRect.Right - currentWindowRect.Left;
        int windowHeight = currentWindowRect.Bottom - currentWindowRect.Top;

        int targetLeft = (int)Math.Round(targetScreen.VirtualLeft + Math.Max(0, (targetScreen.PixelWidth - windowWidth) / 2.0));
        int targetTop = (int)Math.Round(targetScreen.VirtualTop + Math.Max(0, (targetScreen.PixelHeight - windowHeight) / 2.0));

        MoveWindow(windowHandle, targetLeft, targetTop, windowWidth, windowHeight, true);
    }

    private static int? ParseTargetScreenNumber(string normalizedUserRequest, int screenCount)
    {
        if (screenCount <= 1)
        {
            return null;
        }

        if (normalizedUserRequest.Contains("second screen")
            || normalizedUserRequest.Contains("screen 2")
            || normalizedUserRequest.Contains("second monitor")
            || normalizedUserRequest.Contains("monitor 2")
            || normalizedUserRequest.Contains("right screen")
            || normalizedUserRequest.Contains("right monitor"))
        {
            return 2;
        }

        if (normalizedUserRequest.Contains("first screen")
            || normalizedUserRequest.Contains("screen 1")
            || normalizedUserRequest.Contains("main screen")
            || normalizedUserRequest.Contains("left screen")
            || normalizedUserRequest.Contains("left monitor"))
        {
            return 1;
        }

        return null;
    }

    private static IntPtr FindBestTopLevelWindowForProcess(int processId)
    {
        IntPtr matchingWindowHandle = IntPtr.Zero;

        EnumWindows((windowHandle, _) =>
        {
            GetWindowThreadProcessId(windowHandle, out uint windowProcessId);
            if (windowProcessId != processId)
            {
                return true;
            }

            if (!IsWindowVisible(windowHandle))
            {
                return true;
            }

            int windowTextLength = GetWindowTextLength(windowHandle);
            if (windowTextLength == 0)
            {
                return true;
            }

            matchingWindowHandle = windowHandle;
            return false;
        }, IntPtr.Zero);

        return matchingWindowHandle;
    }

    private const int SwRestore = 9;

    private delegate bool EnumWindowsProc(IntPtr windowHandle, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr windowHandle);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr windowHandle, int commandShow);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr windowHandle);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc enumWindowsProc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr windowHandle);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern int GetWindowTextLength(IntPtr windowHandle);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr windowHandle, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr windowHandle, out Rect rectangle);

    [DllImport("user32.dll")]
    private static extern bool MoveWindow(IntPtr windowHandle, int x, int y, int width, int height, bool repaint);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }
}
