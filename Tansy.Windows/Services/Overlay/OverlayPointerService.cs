using Tansy.Windows.Contracts;
using Tansy.Windows.Models;
using System.Diagnostics;
using WinFormsScreen = System.Windows.Forms.Screen;

namespace Tansy.Windows.Services.Overlay;

// Moves the companion orb across all monitors, which may have different scales. All motion is
// worked out in physical desktop pixels, and the overlay of each monitor draws the companion
// while it is there.
public sealed class OverlayPointerService : IOverlayPointerService
{
    private const double FollowOffsetX = 34;
    private const double FollowOffsetY = 28;
    // The resting orb is small, so it can tuck in closer to the mouse.
    private const double StandbyOffset = 20;
    // How long the orb takes to cover about two thirds of the way. Based on time and not on
    // steps, so that it moves the same on every monitor.
    private const double FollowSeconds = 0.06;
    private const double MoveSeconds = 0.11;
    private const double SettledDistance = 0.3;
    // Close enough to say that the user has found what the arrow points at.
    private const double ReachedDistance = 60;

    private readonly FrameClock frameClock;
    private readonly List<MonitorOverlay> monitorOverlays = [];

    private OverlayVisualState visualState = OverlayVisualState.Hidden;
    private string responseText = "";

    private CompanionMotionMode motionMode = CompanionMotionMode.Follow;
    private double currentX;
    private double currentY;
    private double desiredFixedX;
    private double desiredFixedY;
    private bool waitsForMouse;
    private bool hasInitializedPosition;
    private long lastFrameTime;
    // Read by the frame clock's thread.
    private volatile bool isSettled;
    private NativePoint settledCursor;

    private enum CompanionMotionMode
    {
        Follow,
        MoveToFixed
    }

    public OverlayPointerService()
    {
        frameClock = new FrameClock(System.Windows.Application.Current.Dispatcher, NeedsFrame, RenderFrame);
    }

    public Task HideAsync(CancellationToken cancellationToken)
    {
        return ExecuteOnUiThreadAsync(() =>
        {
            frameClock.Stop();
            visualState = OverlayVisualState.Hidden;
            responseText = "";
            foreach (MonitorOverlay overlay in monitorOverlays)
            {
                overlay.ViewModel.VisualState = OverlayVisualState.Hidden;
                overlay.ViewModel.ResponseText = "";
                overlay.Hide();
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

    public Task PointToScreenAsync(double physicalX, double physicalY, CancellationToken cancellationToken)
    {
        return ExecuteOnUiThreadAsync(() =>
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            EnsureMonitorOverlays();
            EnsurePositionInitialized();
            responseText = "";
            visualState = OverlayVisualState.Pointing;
            PushStateToAllWindows();
            BeginMoveToFixed(physicalX, physicalY);
            ShowAllWindows();
        });
    }

    public Task WaitAtTargetAsync(CancellationToken cancellationToken)
    {
        return ExecuteOnUiThreadAsync(() =>
        {
            if (visualState == OverlayVisualState.Pointing && motionMode == CompanionMotionMode.MoveToFixed)
            {
                waitsForMouse = true;
                EnsureTimerRunning();
            }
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
        waitsForMouse = false;
        EnsureTimerRunning();
    }

    private void BeginMoveToFixed(double targetX, double targetY)
    {
        desiredFixedX = targetX;
        desiredFixedY = targetY;
        motionMode = CompanionMotionMode.MoveToFixed;
        waitsForMouse = false;
        EnsureTimerRunning();
    }

    private void EnsureTimerRunning()
    {
        isSettled = false;
        frameClock.Start();
    }

    private bool NeedsFrame()
    {
        if (!isSettled)
        {
            return true;
        }

        NativePoint cursor = GetPhysicalCursor();
        return cursor.X != settledCursor.X || cursor.Y != settledCursor.Y;
    }

    private void RenderFrame()
    {
        if (visualState == OverlayVisualState.Hidden)
        {
            return;
        }

        long now = Stopwatch.GetTimestamp();
        // After a rest or a hiccup, carry on smoothly instead of jumping.
        double elapsedSeconds = Math.Min(Stopwatch.GetElapsedTime(lastFrameTime, now).TotalSeconds, 0.05);
        lastFrameTime = now;

        NativePoint cursor = GetPhysicalCursor();
        if (waitsForMouse && Math.Abs(cursor.X - desiredFixedX) < ReachedDistance && Math.Abs(cursor.Y - desiredFixedY) < ReachedDistance)
        {
            responseText = "";
            visualState = OverlayVisualState.Standby;
            PushStateToAllWindows();
            BeginFollow();
        }
        bool isFollowing = motionMode == CompanionMotionMode.Follow;
        (double desiredX, double desiredY) = isFollowing ? GetFollowAnchor(cursor) : (desiredFixedX, desiredFixedY);
        double share = 1 - Math.Exp(-elapsedSeconds / (isFollowing ? FollowSeconds : MoveSeconds));
        currentX += (desiredX - currentX) * share;
        currentY += (desiredY - currentY) * share;

        settledCursor = cursor;
        isSettled = Math.Abs(desiredX - currentX) < SettledDistance && Math.Abs(desiredY - currentY) < SettledDistance;
        PlaceCompanionInActiveMonitor();
    }

    private void PlaceCompanionInActiveMonitor()
    {
        foreach (MonitorOverlay overlay in monitorOverlays)
        {
            overlay.PlaceCompanion(currentX, currentY);
        }
    }

    private void EnsurePositionInitialized()
    {
        if (hasInitializedPosition)
        {
            return;
        }

        (double anchorX, double anchorY) = GetFollowAnchor(GetPhysicalCursor());
        currentX = anchorX;
        currentY = anchorY;
        hasInitializedPosition = true;
    }

    private (double X, double Y) GetFollowAnchor(NativePoint cursor)
    {
        return visualState == OverlayVisualState.Standby
            ? (cursor.X + StandbyOffset, cursor.Y + StandbyOffset)
            : (cursor.X + FollowOffsetX, cursor.Y + FollowOffsetY);
    }

    internal static bool TryResolvePhysicalTarget(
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
            monitorOverlays.Add(new MonitorOverlay(screen.Bounds));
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
            overlay.Show();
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
