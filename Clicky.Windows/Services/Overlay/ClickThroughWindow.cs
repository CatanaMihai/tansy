using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Clicky.Windows.Services.Overlay;

// A small see-through window that stays on top and never takes clicks or focus. It is only as
// large as what it shows, so moving it costs next to nothing: a window covering the whole
// screen has to be drawn again for every step.
public abstract class ClickThroughWindow : Window
{
    private const int GwlExStyle = -20;
    private const int WsExTransparent = 0x00000020;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpNoActivate = 0x0010;

    private IntPtr windowHandle;
    private int lastX = int.MinValue;
    private int lastY = int.MinValue;

    protected ClickThroughWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = System.Windows.Media.Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        IsHitTestVisible = false;
    }

    // Physical pixels per WPF unit on the monitor the window is on.
    public double PixelsPerUnit => VisualTreeHelper.GetDpi(this).DpiScaleX;

    // Moves the top left corner, in physical desktop pixels.
    public void MoveTo(double physicalX, double physicalY)
    {
        int x = (int)Math.Round(physicalX);
        int y = (int)Math.Round(physicalY);
        if (windowHandle == IntPtr.Zero || (x == lastX && y == lastY))
        {
            return;
        }

        lastX = x;
        lastY = y;
        SetWindowPos(windowHandle, IntPtr.Zero, x, y, 0, 0, SwpNoSize | SwpNoZOrder | SwpNoActivate);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        windowHandle = new WindowInteropHelper(this).Handle;
        int extendedWindowStyle = GetWindowLong(windowHandle, GwlExStyle);
        SetWindowLong(windowHandle, GwlExStyle, extendedWindowStyle | WsExTransparent | WsExToolWindow | WsExNoActivate);
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr windowHandle, int index);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SetWindowLong(IntPtr windowHandle, int index, int newLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr windowHandle, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
}
