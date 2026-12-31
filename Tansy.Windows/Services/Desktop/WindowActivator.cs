using System.Diagnostics;
using System.Runtime.InteropServices;
using Tansy.Windows.Infrastructure;

namespace Tansy.Windows.Services.Desktop;

// Brings a window to the front and checks that it is really there. Windows often refuses the
// request from a background program, and keys sent afterwards then land in another app: a file name
// meant for the browser's tab search was once pasted into a chat and sent.
internal static class WindowActivator
{
    private static readonly TimeSpan LongestWait = TimeSpan.FromMilliseconds(400);

    public static bool BringToFront(IntPtr window)
    {
        if (!IsWindow(window))
        {
            return false;
        }

        if (IsIconic(window))
        {
            ShowWindowAsync(window, SwRestore);
            WaitUntil(() => !IsIconic(window));
        }

        // An app with an open dialog can only be used through that dialog.
        IntPtr target = GetLastActivePopup(window);
        if (target == IntPtr.Zero || !IsWindowVisible(target))
        {
            target = window;
        }

        SetForegroundWindow(target);
        if (WaitUntil(() => IsInFront(window)))
        {
            return true;
        }

        SetForegroundWithSharedInput(target);
        if (WaitUntil(() => IsInFront(window)))
        {
            return true;
        }

        // Windows allows the change to the program that sent the last input. This key does nothing.
        keybd_event(UnassignedKey, 0, 0, UIntPtr.Zero);
        keybd_event(UnassignedKey, 0, KeyUp, UIntPtr.Zero);
        SetForegroundWindow(target);
        bool isInFront = WaitUntil(() => IsInFront(window));
        if (!isInFront)
        {
            TansyWindowsLogger.Log("WindowActivator: Windows did not bring the window to the front.");
        }

        return isInFront;
    }

    public static bool IsInFront(IntPtr window)
    {
        IntPtr foreground = GetForegroundWindow();
        return foreground != IntPtr.Zero
            && (foreground == window || GetAncestor(foreground, RootOwner) == window);
    }

    public static bool Minimize(IntPtr window)
    {
        ShowWindowAsync(window, SwMinimize);
        return WaitUntil(() => IsIconic(window));
    }

    public static bool Maximize(IntPtr window)
    {
        ShowWindowAsync(window, SwMaximize);
        return WaitUntil(() => IsZoomed(window));
    }

    public static bool Restore(IntPtr window)
    {
        ShowWindowAsync(window, SwRestore);
        return WaitUntil(() => !IsIconic(window));
    }

    // Keeps the window's size where it fits, and keeps a maximized window maximized.
    public static bool MoveToScreen(IntPtr window, System.Drawing.Rectangle screen)
    {
        if (IsIconic(window))
        {
            Restore(window);
        }

        bool wasMaximized = IsZoomed(window);
        if (wasMaximized)
        {
            ShowWindowAsync(window, SwRestore);
            WaitUntil(() => !IsZoomed(window));
        }

        GetWindowRect(window, out Rect bounds);
        int width = Math.Min(bounds.Right - bounds.Left, screen.Width);
        int height = Math.Min(bounds.Bottom - bounds.Top, screen.Height);
        bool wasMoved = SetWindowPos(
            window,
            IntPtr.Zero,
            screen.Left + ((screen.Width - width) / 2),
            screen.Top + ((screen.Height - height) / 2),
            width,
            height,
            NoZOrder | NoActivate);

        if (wasMaximized)
        {
            Maximize(window);
        }

        return wasMoved;
    }

    public static bool WaitUntil(Func<bool> condition) => WaitUntil(condition, LongestWait);

    public static bool WaitUntil(Func<bool> condition, TimeSpan longestWait)
    {
        Stopwatch stopwatch = Stopwatch.StartNew();
        while (!condition())
        {
            if (stopwatch.Elapsed > longestWait)
            {
                return false;
            }

            Thread.Sleep(15);
        }

        return true;
    }

    // While two threads share their input, Windows treats them as one program.
    private static void SetForegroundWithSharedInput(IntPtr window)
    {
        uint currentThread = GetCurrentThreadId();
        uint foregroundThread = GetWindowThreadProcessId(GetForegroundWindow(), out _);
        bool isAttached = foregroundThread != 0
            && foregroundThread != currentThread
            && AttachThreadInput(currentThread, foregroundThread, true);
        try
        {
            BringWindowToTop(window);
            SetForegroundWindow(window);
        }
        finally
        {
            if (isAttached)
            {
                AttachThreadInput(currentThread, foregroundThread, false);
            }
        }
    }

    private const int SwMaximize = 3;
    private const int SwMinimize = 6;
    private const int SwRestore = 9;
    private const uint RootOwner = 3;
    private const uint NoZOrder = 0x0004;
    private const uint NoActivate = 0x0010;
    private const byte UnassignedKey = 0xE8;
    private const uint KeyUp = 0x0002;

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    private static extern bool IsIconic(IntPtr window);

    [DllImport("user32.dll")]
    private static extern bool IsZoomed(IntPtr window);

    // Unlike ShowWindow, this does not wait for an app that has stopped responding.
    [DllImport("user32.dll")]
    private static extern bool ShowWindowAsync(IntPtr window, int command);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool BringWindowToTop(IntPtr window);

    [DllImport("user32.dll")]
    private static extern IntPtr GetLastActivePopup(IntPtr window);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr window, uint kind);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr window, out Rect bounds);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int width, int height, uint flags);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("user32.dll")]
    private static extern bool AttachThreadInput(uint thread, uint otherThread, bool attach);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte key, byte scanCode, uint flags, UIntPtr extraInfo);
}
