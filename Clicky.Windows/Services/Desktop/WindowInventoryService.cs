using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Clicky.Windows.Contracts;
using Clicky.Windows.Infrastructure;
using Clicky.Windows.Models.Desktop;

namespace Clicky.Windows.Services.Desktop;

public sealed class WindowInventoryService : IWindowInventoryService
{
    public IReadOnlyList<WindowInfo> GetOpenWindows()
    {
        List<WindowInfo> windows = [];

        EnumWindows((hWnd, _) =>
        {
            if (!IsWindowVisible(hWnd))
            {
                return true;
            }

            int titleLength = GetWindowTextLength(hWnd);
            if (titleLength == 0)
            {
                return true;
            }

            StringBuilder titleBuilder = new(titleLength + 1);
            GetWindowText(hWnd, titleBuilder, titleBuilder.Capacity);
            string title = titleBuilder.ToString();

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
