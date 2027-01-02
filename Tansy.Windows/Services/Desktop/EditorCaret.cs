using System.Runtime.InteropServices;
using System.Windows.Automation;
using Tansy.Windows.Infrastructure;
using Tansy.Windows.Models;
using Tansy.Windows.Models.Desktop;
using Tansy.Windows.Services.Overlay;

namespace Tansy.Windows.Services.Desktop;

// Puts the text cursor where code is about to go: at the end of a line, or with the whole line
// selected when it is written over.
internal static class EditorCaret
{
    private static readonly string[] VsCodeProcessNames = ["code", "code - insiders", "cursor", "vscodium", "windsurf"];

    public static bool IsAboveFirstLine(DesktopAction action) => action is { LineNumber: 0 };

    public static async Task<bool> PlaceAsync(
        DesktopAction action,
        WindowInfo window,
        IReadOnlyList<CompanionScreenCapture> screenCaptures,
        CancellationToken cancellationToken)
    {
        // A line number is exact. A place in a picture can be one line off.
        bool isAtLine = action.LineNumber is int line && VsCodeProcessNames.Contains(window.ProcessName.ToLowerInvariant())
            ? await GoToLineAsync(window, line, cancellationToken)
            : !IsAboveFirstLine(action) && await ClickAsync(action, window, screenCaptures, cancellationToken);
        if (!isAtLine || IsInTerminal() || !WindowActivator.IsInFront(window.Handle))
        {
            return false;
        }

        if (IsAboveFirstLine(action))
        {
            return KeyboardInput.TryPress("ctrl", "home");
        }

        // The first Home may stop at the first word instead of at the start of the line.
        return action.ReplacesLine
            ? KeyboardInput.TryPress("end", "shift", "home", "shift", "home")
            : KeyboardInput.TryPress("end");
    }

    private static async Task<bool> GoToLineAsync(WindowInfo window, int line, CancellationToken cancellationToken)
    {
        // Ctrl+1 leaves the terminal or a side bar for the editor, where Ctrl+G asks for a line.
        if (!KeyboardInput.TryPress("ctrl", "1"))
        {
            return false;
        }
        await Task.Delay(150, cancellationToken);
        if (!WindowActivator.IsInFront(window.Handle) || !KeyboardInput.TryPress("ctrl", "g"))
        {
            return false;
        }
        // With a dialog open, the number goes nowhere and Enter presses one of its buttons.
        if (!await IsAskingForLineAsync(cancellationToken)
            || !WindowActivator.IsInFront(window.Handle)
            || !KeyboardInput.TryPress([.. Math.Max(1, line).ToString().Select(digit => digit.ToString()), "enter"]))
        {
            return false;
        }
        await Task.Delay(250, cancellationToken);
        return true;
    }

    // Whether the box for a line number has the keyboard. The editor itself is never just "input".
    private static async Task<bool> IsAskingForLineAsync(CancellationToken cancellationToken)
    {
        const int longestWaitInSteps = 15;
        for (int step = 0; step < longestWaitInSteps; step += 1)
        {
            await Task.Delay(100, cancellationToken);
            try
            {
                AutomationElement.AutomationElementInformation focused = AutomationElement.FocusedElement.Current;
                string[] classNames = focused.ClassName.Split(' ');
                bool isBox = focused.ControlType == ControlType.Edit && classNames.Contains("input");
                // VS Code reports the row below the box, "Type a line number to go to (from 1 to 20)".
                bool isRowBelowBox = focused.ControlType == ControlType.ListItem && classNames.Contains("monaco-list-row") && focused.Name.Any(char.IsDigit);
                if (isBox || isRowBelowBox)
                {
                    return true;
                }
            }
            catch (Exception exception) when (exception is ElementNotAvailableException or InvalidOperationException or COMException)
            {
                // The focus is just moving.
            }
        }

        TansyWindowsLogger.Log("EditorCaret: the editor did not ask for a line number.");
        return false;
    }

    private static async Task<bool> ClickAsync(DesktopAction action, WindowInfo window, IReadOnlyList<CompanionScreenCapture> screenCaptures, CancellationToken cancellationToken)
    {
        PointInstruction place = new()
        {
            SpokenText = "",
            ElementLabel = null,
            ScreenNumber = action.CoordinateScreenNumber,
            PixelX = action.CoordinateX,
            PixelY = action.CoordinateY
        };
        if (!OverlayPointerService.TryResolvePhysicalTarget(place, screenCaptures, out double x, out double y))
        {
            return false;
        }

        // Another window, or Tansy's own, can lie over the editor.
        NativePoint point = new() { X = (int)x, Y = (int)y };
        if (GetAncestor(WindowFromPoint(point), RootWindow) != window.Handle)
        {
            TansyWindowsLogger.Log("EditorCaret: something else is on top of the editor at that place.");
            return false;
        }

        SetCursorPos(point.X, point.Y);
        await Task.Delay(80, cancellationToken);
        mouse_event(LeftDown, 0, 0, 0, UIntPtr.Zero);
        mouse_event(LeftUp, 0, 0, 0, UIntPtr.Zero);
        await Task.Delay(150, cancellationToken);
        return true;
    }

    // The terminal inside an editor, where a pasted line would run.
    private static bool IsInTerminal()
    {
        try
        {
            AutomationElement.AutomationElementInformation focused = AutomationElement.FocusedElement.Current;
            return focused.ClassName.Contains("xterm", StringComparison.OrdinalIgnoreCase)
                || focused.Name.StartsWith("Terminal", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception)
        {
            TansyWindowsLogger.Log($"EditorCaret: could not tell what has the keyboard: {exception.Message}");
            return false;
        }
    }

    private const uint RootWindow = 2;
    private const uint LeftDown = 0x0002;
    private const uint LeftUp = 0x0004;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(NativePoint point);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr window, uint flags);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern void mouse_event(uint flags, uint x, uint y, uint data, UIntPtr extraInfo);
}
