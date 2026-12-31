using Clicky.Windows.Contracts;
using Clicky.Windows.Models;
using System.Windows;
using System.Windows.Threading;
using WinFormsScreen = System.Windows.Forms.Screen;

namespace Clicky.Windows.Services.Overlay;

// Renders the companion cursor across a mixed-DPI multi-monitor desktop. Because a
// single WPF window cannot be coordinate-correct across monitors with different DPI,
// this service creates one transparent overlay window per monitor (each gets its own
// correct per-monitor DPI) and draws the companion in whichever monitor currently
// contains it. All motion math is done in physical virtual-desktop pixels; each
// window converts to its own DIP space when placing the companion.
public sealed class OverlayPointerService : IOverlayPointerService
{
    private const double FollowOffsetX = 34;
    private const double FollowOffsetY = 28;
    // The resting orb is small, so it can tuck in closer to the mouse.
    private const double StandbyOffset = 20;
    private const double FollowSmoothing = 0.12;
    private const double MoveSmoothing = 0.14;

    private readonly DispatcherTimer animationTimer;
    private readonly List<MonitorOverlay> monitorOverlays = [];

    private OverlayVisualState visualState = OverlayVisualState.Hidden;
    private string responseText = "";

    private CompanionMotionMode motionMode = CompanionMotionMode.Follow;
    private double currentX;
    private double currentY;
    private double desiredFixedX;
    private double desiredFixedY;
    private bool hasInitializedPosition;

    private enum CompanionMotionMode
    {
        Follow,
        MoveToFixed
    }

    private sealed class MonitorOverlay
    {
        public required OverlayWindow Window { get; init; }
        public required OverlayWindowViewModel ViewModel { get; init; }
    }

    public OverlayPointerService()
    {
        animationTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(16)
        };
        animationTimer.Tick += HandleAnimationTick;
    }

    public Task HideAsync(CancellationToken cancellationToken)
    {
        return ExecuteOnUiThreadAsync(() =>
        {
            animationTimer.Stop();
            visualState = OverlayVisualState.Hidden;
            responseText = "";
            foreach (MonitorOverlay overlay in monitorOverlays)
            {
                overlay.ViewModel.VisualState = OverlayVisualState.Hidden;
                overlay.ViewModel.ResponseText = "";
                overlay.ViewModel.PointerVisibility = Visibility.Collapsed;
                overlay.Window.Hide();
            }
        });
    }

    public Task ShowStandbyAsync(CancellationToken cancellationToken) =>
        ShowFollowStateAsync(OverlayVisualState.Standby, clearResponse: true);

    public Task ShowListeningAsync(CancellationToken cancellationToken) =>
        ShowFollowStateAsync(OverlayVisualState.Listening, clearResponse: true);

    public Task ShowProcessingAsync(CancellationToken cancellationToken) =>
        ShowFollowStateAsync(OverlayVisualState.Processing, clearResponse: false);

    public Task ShowExecutingAsync(CancellationToken cancellationToken) =>
        ShowFollowStateAsync(OverlayVisualState.Executing, clearResponse: false);

    public Task ShowResponseTextAsync(string responseText, CancellationToken cancellationToken)
    {
        return ExecuteOnUiThreadAsync(() =>
        {
            EnsureMonitorOverlays();
            EnsurePositionInitialized();
            this.responseText = responseText;
            visualState = OverlayVisualState.Responding;
            PushStateToAllWindows();
            // After acting, ease back toward the user's cursor (return-to-follow).
            BeginFollow();
            ShowAllWindows();
        });
    }

    public Task ShowExecutingAtAsync(PointInstruction pointInstruction, IReadOnlyList<CompanionScreenCapture> screenCaptures, CancellationToken cancellationToken)
    {
        return ExecuteOnUiThreadAsync(() =>
        {
            EnsureMonitorOverlays();
            EnsurePositionInitialized();
            visualState = OverlayVisualState.Executing;
            PushStateToAllWindows();

            if (TryResolvePhysicalTarget(pointInstruction, screenCaptures, out double targetX, out double targetY))
            {
                BeginMoveToFixed(targetX, targetY);
            }
            else
            {
                BeginFollow();
            }

            ShowAllWindows();
        });
    }

    public Task PointToAsync(PointInstruction pointInstruction, IReadOnlyList<CompanionScreenCapture> screenCaptures, CancellationToken cancellationToken)
    {
        return ExecuteOnUiThreadAsync(() =>
        {
            EnsureMonitorOverlays();
            EnsurePositionInitialized();

            if (!TryResolvePhysicalTarget(pointInstruction, screenCaptures, out double targetX, out double targetY))
            {
                return;
            }

            visualState = OverlayVisualState.Pointing;
            PushStateToAllWindows();
            BeginMoveToFixed(targetX, targetY);
            ShowAllWindows();
        });
    }

    private Task ShowFollowStateAsync(OverlayVisualState state, bool clearResponse)
    {
        return ExecuteOnUiThreadAsync(() =>
        {
            EnsureMonitorOverlays();
            EnsurePositionInitialized();
            if (clearResponse)
            {
                responseText = "";
            }
            visualState = state;
            PushStateToAllWindows();
            BeginFollow();
            ShowAllWindows();
        });
    }

    // ── Motion model (all in physical virtual-desktop pixels) ──────────────

    private void BeginFollow()
    {
        motionMode = CompanionMotionMode.Follow;
        EnsureTimerRunning();
    }

    private void BeginMoveToFixed(double targetX, double targetY)
    {
        desiredFixedX = targetX;
        desiredFixedY = targetY;
        motionMode = CompanionMotionMode.MoveToFixed;
        EnsureTimerRunning();
    }

    private void EnsureTimerRunning()
    {
        if (!animationTimer.IsEnabled)
        {
            animationTimer.Start();
        }
    }

    private void HandleAnimationTick(object? sender, EventArgs e)
    {
        if (visualState == OverlayVisualState.Hidden)
        {
            return;
        }

        double desiredX;
        double desiredY;
        double smoothing;

        if (motionMode == CompanionMotionMode.Follow)
        {
            (desiredX, desiredY) = GetFollowAnchor();
            smoothing = FollowSmoothing;
        }
        else
        {
            desiredX = desiredFixedX;
            desiredY = desiredFixedY;
            smoothing = MoveSmoothing;
        }

        currentX += (desiredX - currentX) * smoothing;
        currentY += (desiredY - currentY) * smoothing;

        PlaceCompanionInActiveMonitor();
    }

    private void PlaceCompanionInActiveMonitor()
    {
        foreach (MonitorOverlay overlay in monitorOverlays)
        {
            overlay.Window.PlaceCompanion(currentX, currentY);
        }
    }

    private void EnsurePositionInitialized()
    {
        if (hasInitializedPosition)
        {
            return;
        }

        (double anchorX, double anchorY) = GetFollowAnchor();
        currentX = anchorX;
        currentY = anchorY;
        hasInitializedPosition = true;
    }

    private (double X, double Y) GetFollowAnchor()
    {
        NativePoint cursor = GetPhysicalCursor();
        return visualState == OverlayVisualState.Standby
            ? (cursor.X + StandbyOffset, cursor.Y + StandbyOffset)
            : (cursor.X + FollowOffsetX, cursor.Y + FollowOffsetY);
    }

    private static bool TryResolvePhysicalTarget(
        PointInstruction pointInstruction,
        IReadOnlyList<CompanionScreenCapture> screenCaptures,
        out double targetX,
        out double targetY)
    {
        targetX = 0;
        targetY = 0;

        CompanionScreenCapture? targetScreenCapture = ResolveTargetScreenCapture(pointInstruction, screenCaptures);
        if (targetScreenCapture is null || !pointInstruction.PixelX.HasValue || !pointInstruction.PixelY.HasValue)
        {
            return false;
        }

        int physicalX = ConvertPlannerPixelToPhysicalPixel(
            (int)Math.Round(pointInstruction.PixelX.Value),
            targetScreenCapture.PlannerPixelWidth,
            targetScreenCapture.PixelWidth);

        int physicalY = ConvertPlannerPixelToPhysicalPixel(
            (int)Math.Round(pointInstruction.PixelY.Value),
            targetScreenCapture.PlannerPixelHeight,
            targetScreenCapture.PixelHeight);

        targetX = targetScreenCapture.VirtualLeft + physicalX;
        targetY = targetScreenCapture.VirtualTop + physicalY;
        return true;
    }

    // ── Window lifecycle ──────────────────────────────────────────────────

    private void EnsureMonitorOverlays()
    {
        if (monitorOverlays.Count > 0)
        {
            return;
        }

        foreach (WinFormsScreen screen in WinFormsScreen.AllScreens)
        {
            OverlayWindowViewModel viewModel = new();
            OverlayWindow window = new()
            {
                DataContext = viewModel,
                MonitorPhysicalLeft = screen.Bounds.Left,
                MonitorPhysicalTop = screen.Bounds.Top,
                MonitorPhysicalWidth = screen.Bounds.Width,
                MonitorPhysicalHeight = screen.Bounds.Height
            };

            monitorOverlays.Add(new MonitorOverlay { Window = window, ViewModel = viewModel });
        }
    }

    private void PushStateToAllWindows()
    {
        foreach (MonitorOverlay overlay in monitorOverlays)
        {
            overlay.ViewModel.VisualState = visualState;
            overlay.ViewModel.ResponseText = responseText;
        }
    }

    private void ShowAllWindows()
    {
        foreach (MonitorOverlay overlay in monitorOverlays)
        {
            if (!overlay.Window.IsVisible)
            {
                overlay.Window.Show();
            }

            overlay.Window.ApplyMonitorBounds();
        }

        // Render the companion immediately so it appears without waiting a tick.
        PlaceCompanionInActiveMonitor();
    }

    private static CompanionScreenCapture? ResolveTargetScreenCapture(PointInstruction pointInstruction, IReadOnlyList<CompanionScreenCapture> screenCaptures)
    {
        if (pointInstruction.ScreenNumber.HasValue)
        {
            int screenNumber = pointInstruction.ScreenNumber.Value;
            int screenIndex = screenNumber >= 1 ? screenNumber - 1 : screenNumber;
            if (screenIndex >= 0 && screenIndex < screenCaptures.Count)
            {
                return screenCaptures[screenIndex];
            }
        }

        return screenCaptures.FirstOrDefault(screenCapture => screenCapture.IsCursorScreen)
            ?? screenCaptures.FirstOrDefault();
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

    private static NativePoint GetPhysicalCursor()
    {
        _ = GetCursorPos(out NativePoint nativeCursorPoint);
        return nativeCursorPoint;
    }

    private static Task ExecuteOnUiThreadAsync(Action action)
    {
        return System.Windows.Application.Current.Dispatcher.InvokeAsync(action).Task;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint point);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }
}
