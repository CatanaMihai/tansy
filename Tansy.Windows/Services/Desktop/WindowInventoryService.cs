using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Tansy.Windows.Contracts;
using Tansy.Windows.Infrastructure;
using Tansy.Windows.Models.Desktop;

namespace Tansy.Windows.Services.Desktop;

public sealed class WindowInventoryService : IWindowInventoryService
{
    private static readonly ConcurrentDictionary<string, string> AppNamesByPath = new(StringComparer.OrdinalIgnoreCase);

    // From front to back.
    public IReadOnlyList<WindowInfo> GetOpenWindows()
    {
        List<WindowInfo> windows = [];

        EnumWindows((hWnd, _) =>
        {
            if (!IsWindowVisible(hWnd))
            {
                return true;
            }

            string title = GetTitle(hWnd);
            if (title.Length == 0 || IsHiddenSystemWindow(hWnd))
            {
                return true;
            }

            GetWindowThreadProcessId(hWnd, out uint processId);

            string processName = "";
            string executablePath = "";
            try
            {
                Process process = Process.GetProcessById((int)processId);
                processName = process.ProcessName;
                try
                {
                    executablePath = process.MainModule?.FileName ?? "";
                }
                catch
                {
                    executablePath = "";
                }
            }
            catch
            {
                return true;
            }

            bool isMinimized = IsIconic(hWnd);
            bool isMaximized = IsZoomed(hWnd);

            GetWindowRect(hWnd, out Rect rect);

            windows.Add(new WindowInfo
            {
                Handle = hWnd,
                Title = title,
                ProcessName = processName,
                AppName = GetAppName(processName, executablePath),
                ExecutablePath = executablePath,
                ProcessId = (int)processId,
                IsMinimized = isMinimized,
                IsMaximized = isMaximized,
                Left = rect.Left,
                Top = rect.Top,
                Width = rect.Right - rect.Left,
                Height = rect.Bottom - rect.Top
            });

            return true;
        }, IntPtr.Zero);

        return windows;
    }

    public WindowInfo? GetForegroundWindow()
    {
        IntPtr hWnd = GetForegroundWindowNative();
        if (hWnd == IntPtr.Zero)
        {
            return null;
        }

        IReadOnlyList<WindowInfo> all = GetOpenWindows();
        return all.FirstOrDefault(w => w.Handle == hWnd);
    }

    public IReadOnlyList<WindowInfo> FindWindowsByAppName(string appName)
    {
        string normalized = appName.Trim().ToLowerInvariant();
        return GetOpenWindows()
            .Where(w => w.ProcessName.ToLowerInvariant().Contains(normalized)
                || w.Title.ToLowerInvariant().Contains(normalized))
            .ToList();
    }

    public IReadOnlyList<WindowInfo> FindWindowsByTitleFragment(string titleFragment)
    {
        string normalized = titleFragment.Trim().ToLowerInvariant();
        return GetOpenWindows()
            .Where(w => w.Title.ToLowerInvariant().Contains(normalized))
            .ToList();
    }

    public static string GetTitle(IntPtr window)
    {
        StringBuilder title = new(GetWindowTextLength(window) + 1);
        GetWindowText(window, title, title.Capacity);
        return title.ToString();
    }

    // The desktop itself, overlays that Alt+Tab leaves out too, and apps that Windows or the app
    // keeps ready in the background without showing them.
    private static bool IsHiddenSystemWindow(IntPtr window)
    {
        long style = GetWindowLongPtr(window, ExtendedStyle).ToInt64();
        if ((style & (ToolWindow | NoActivate)) != 0 && (style & AppWindow) == 0)
        {
            return true;
        }

        // Windows on another virtual desktop are cloaked as well, but by the shell.
        bool isCloaked = DwmGetWindowAttribute(window, CloakedAttribute, out int cloaked, sizeof(int)) == 0 && cloaked != 0;
        StringBuilder className = new(64);
        GetClassName(window, className, className.Capacity);
        return className.ToString() switch
        {
            "Progman" or "WorkerW" => true,
            "ApplicationFrameWindow" or "Windows.UI.Core.CoreWindow" => isCloaked,
            _ => isCloaked && cloaked != CloakedByShell
        };
    }

    private static string GetAppName(string processName, string executablePath)
    {
        // Windows calls it "Windows Explorer", but nobody else does.
        if (processName.Equals("explorer", StringComparison.OrdinalIgnoreCase))
        {
            return "File Explorer";
        }

        // Store apps share this process, so only their title says which app it is.
        if (executablePath.Length == 0 || processName.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
        {
            return "";
        }

        return AppNamesByPath.GetOrAdd(executablePath, path =>
        {
            try
            {
                return FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim() ?? "";
            }
            catch (System.IO.IOException)
            {
                return "";
            }
        });
    }

    private const int CloakedAttribute = 14;
    private const int CloakedByShell = 2;
    private const int ExtendedStyle = -20;
    private const long ToolWindow = 0x00000080;
    private const long AppWindow = 0x00040000;
    private const long NoActivate = 0x08000000;

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int index);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr hWnd, int attribute, out int value, int size);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder className, int maxCount);

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc enumProc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern int GetWindowTextLength(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int maxCount);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hWnd, out Rect rect);

    [DllImport("user32.dll", EntryPoint = "GetForegroundWindow")]
    private static extern IntPtr GetForegroundWindowNative();

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }
}
