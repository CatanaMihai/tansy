using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Clicky.Windows.Services.Overlay;

public partial class OverlayWindow : Window
{
    private const int GwlExStyle = -20;
    private const int WsExTransparent = 0x00000020;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;

    private const uint SwpNoActivate = 0x0010;
    private const uint SwpNoZOrder = 0x0004;
    private static readonly IntPtr HwndTopmost = new(-1);

    // The physical-pixel bounds of the monitor this window covers. Set before the
    // window is shown so the window can size itself exactly to one monitor, which
    // is required for correct rendering under mixed per-monitor DPI.
    public int MonitorPhysicalLeft { get; set; }
    public int MonitorPhysicalTop { get; set; }
    public int MonitorPhysicalWidth { get; set; }
    public int MonitorPhysicalHeight { get; set; }

    public OverlayWindow()
    {
        InitializeComponent();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        IntPtr windowHandle = new WindowInteropHelper(this).Handle;
        int extendedWindowStyle = GetWindowLong(windowHandle, GwlExStyle);
        SetWindowLong(windowHandle, GwlExStyle, extendedWindowStyle | WsExTransparent | WsExToolWindow | WsExNoActivate);

        ApplyMonitorBounds();
    }

    // Position and size this window to exactly cover its monitor, using physical
    // pixels via SetWindowPos so WPF's per-monitor DPI scaling does not distort it.
    public void ApplyMonitorBounds()
    {
        IntPtr windowHandle = new WindowInteropHelper(this).Handle;
        if (windowHandle == IntPtr.Zero || MonitorPhysicalWidth <= 0 || MonitorPhysicalHeight <= 0)
        {
            return;
        }

        SetWindowPos(
            windowHandle,
            HwndTopmost,
            MonitorPhysicalLeft,
            MonitorPhysicalTop,
            MonitorPhysicalWidth,
            MonitorPhysicalHeight,
            SwpNoActivate | SwpNoZOrder);
    }

    // Place the companion cursor given a point in physical virtual-desktop pixels.
    // Returns true when the point falls inside this monitor (and the pointer is
    // shown here); false otherwise (pointer hidden in this window).
    public bool PlaceCompanion(double physicalX, double physicalY)
    {
        if (DataContext is not OverlayWindowViewModel viewModel)
        {
            return false;
        }

        bool insideMonitor =
            physicalX >= MonitorPhysicalLeft
            && physicalX < MonitorPhysicalLeft + MonitorPhysicalWidth
            && physicalY >= MonitorPhysicalTop
            && physicalY < MonitorPhysicalTop + MonitorPhysicalHeight;

        if (!insideMonitor)
        {
            if (viewModel.PointerVisibility != Visibility.Collapsed)
            {
                viewModel.PointerVisibility = Visibility.Collapsed;
            }
            return false;
        }

        // Convert physical desktop pixels into this window's device-independent
        // (DIP) coordinate space using the window's actual DPI.
        double dipPerPixel = GetDipPerPixel();
        double localDipX = (physicalX - MonitorPhysicalLeft) * dipPerPixel;
        double localDipY = (physicalY - MonitorPhysicalTop) * dipPerPixel;

        // Center the 44x44 companion grid on the hotspot.
        viewModel.PointerLeft = localDipX - 22;
        viewModel.PointerTop = localDipY - 22;
        viewModel.BubbleLeft = localDipX + 26;
        viewModel.BubbleTop = Math.Max(8, localDipY - 40);

        if (viewModel.PointerVisibility != Visibility.Visible)
        {
            viewModel.PointerVisibility = Visibility.Visible;
        }

        return true;
    }

    private double GetDipPerPixel()
    {
        try
        {
            PresentationSource? presentationSource = PresentationSource.FromVisual(this);
            if (presentationSource?.CompositionTarget is not null)
            {
                // TransformFromDevice maps device pixels -> DIPs; M11 is the X scale.
                double scale = presentationSource.CompositionTarget.TransformFromDevice.M11;
                if (scale > 0)
                {
                    return scale;
                }
            }
        }
        catch
        {
            // Fall through to the VisualTreeHelper DPI below.
        }

        try
        {
            DpiScale dpi = VisualTreeHelper.GetDpi(this);
            if (dpi.DpiScaleX > 0)
            {
                return 1.0 / dpi.DpiScaleX;
            }
        }
        catch
        {
            // Default to 1:1 if DPI cannot be resolved.
        }

        return 1.0;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int GetWindowLong(IntPtr windowHandle, int index);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int SetWindowLong(IntPtr windowHandle, int index, int newLong);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr windowHandle, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
}
