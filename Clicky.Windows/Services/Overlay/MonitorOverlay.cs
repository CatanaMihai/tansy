using System.Windows;

namespace Clicky.Windows.Services.Overlay;

// The orb and bubble for one monitor. Each monitor has its own pair, because a window is only
// drawn sharply at the scale of the monitor it was made for. Positions are physical pixels.
public sealed class MonitorOverlay
{
    private const double BubbleGap = 30;
    private const double BubbleRise = 24;
    private const double ScreenEdgeGap = 12;
    private const double TaskbarAllowance = 60;

    private readonly System.Drawing.Rectangle bounds;
    private readonly OverlayWindow orbWindow;
    private readonly BubbleWindow bubbleWindow;
    private double companionX;
    private double companionY;

    public OverlayWindowViewModel ViewModel { get; } = new();

    public MonitorOverlay(System.Drawing.Rectangle monitorBounds)
    {
        bounds = monitorBounds;
        orbWindow = new OverlayWindow { DataContext = ViewModel };
        bubbleWindow = new BubbleWindow { DataContext = ViewModel };
        // The answer grows as it arrives, which can leave no room on the side it was on.
        bubbleWindow.SizeChanged += (_, _) => PlaceBubble();
    }

    public void Show()
    {
        foreach (ClickThroughWindow window in (ClickThroughWindow[])[orbWindow, bubbleWindow])
        {
            if (!window.IsVisible)
            {
                window.Show();
                // Onto its own monitor first, so that it takes on that monitor's scale.
                window.MoveTo(bounds.Left + bounds.Width / 2.0, bounds.Top + bounds.Height / 2.0);
            }
        }
    }

    public void Hide()
    {
        ViewModel.PointerVisibility = Visibility.Collapsed;
        orbWindow.Hide();
        bubbleWindow.Hide();
    }

    // Shows the companion here when the point is on this monitor.
    public void PlaceCompanion(double physicalX, double physicalY)
    {
        bool isOnThisMonitor =
            physicalX >= bounds.Left && physicalX < bounds.Right
            && physicalY >= bounds.Top && physicalY < bounds.Bottom;
        if (isOnThisMonitor)
        {
            companionX = physicalX;
            companionY = physicalY;
            double halfSize = orbWindow.Width / 2 * orbWindow.PixelsPerUnit;
            orbWindow.MoveTo(physicalX - halfSize, physicalY - halfSize);
            PlaceBubble();
        }

        Visibility visibility = isOnThisMonitor ? Visibility.Visible : Visibility.Collapsed;
        if (ViewModel.PointerVisibility != visibility)
        {
            ViewModel.PointerVisibility = visibility;
        }
    }

    // To the right of the orb, or to the left when it would run off the screen.
    private void PlaceBubble()
    {
        if (ViewModel.BubbleVisibility != Visibility.Visible)
        {
            return;
        }

        double scale = bubbleWindow.PixelsPerUnit;
        double width = bubbleWindow.ActualWidth * scale;
        double height = bubbleWindow.ActualHeight * scale;
        double left = companionX + BubbleGap * scale;
        if (left + width > bounds.Right - ScreenEdgeGap * scale)
        {
            left = companionX - BubbleGap * scale - width;
        }

        double top = Math.Min(companionY - BubbleRise * scale, bounds.Bottom - TaskbarAllowance * scale - height);
        bubbleWindow.MoveTo(
            Math.Max(bounds.Left + ScreenEdgeGap * scale, left),
            Math.Max(bounds.Top + ScreenEdgeGap * scale, top));
    }
}
