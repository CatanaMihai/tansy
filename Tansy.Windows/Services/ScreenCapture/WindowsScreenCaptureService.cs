using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Tansy.Windows.Contracts;
using Tansy.Windows.Infrastructure;
using Tansy.Windows.Models;
using Tansy.Windows.Models.Desktop;

namespace Tansy.Windows.Services.ScreenCapture;

public sealed class WindowsScreenCaptureService : IScreenCaptureService
{
    private const int MaxPlannerImageLongestEdge = 1600;
    private const int MaxCloseUpWidth = 1800;

    public Task<IReadOnlyList<CompanionScreenCapture>> CaptureAllScreensAsync(CancellationToken cancellationToken)
    {
        List<CompanionScreenCapture> screenCaptures = [];
        System.Drawing.Point cursorPosition = Cursor.Position;

        Screen[] orderedScreens = Screen.AllScreens
            .OrderBy(screen => screen.Bounds.Left)
            .ThenBy(screen => screen.Bounds.Top)
            .ToArray();

        for (int screenIndex = 0; screenIndex < orderedScreens.Length; screenIndex += 1)
        {
            Screen screen = orderedScreens[screenIndex];
            Rectangle bounds = screen.Bounds;

            bool isCursorScreen = bounds.Contains(cursorPosition);
            CompanionScreenCapture? screenCapture = TryCaptureSingleScreen(screenIndex, screen, bounds, isCursorScreen);
            if (screenCapture is not null)
            {
                screenCaptures.Add(screenCapture);
            }
        }

        return Task.FromResult<IReadOnlyList<CompanionScreenCapture>>(screenCaptures);
    }

    public CompanionScreenCapture? CaptureWindowCloseUp(WindowInfo window, int? centerX = null)
    {
        try
        {
            Rectangle windowBounds = new(window.Left, window.Top, window.Width, window.Height);
            Rectangle closeUpBounds = Rectangle.Intersect(windowBounds, Screen.FromRectangle(windowBounds).Bounds);
            if (closeUpBounds.Width > MaxCloseUpWidth)
            {
                // Shrinking a whole ultrawide window would blur the text again, so show the part
                // around the mouse.
                int cropCenterX = centerX
                    ?? (closeUpBounds.Contains(Cursor.Position)
                        ? Cursor.Position.X
                        : closeUpBounds.Left + (closeUpBounds.Width / 2));
                int left = Math.Clamp(cropCenterX - (MaxCloseUpWidth / 2), closeUpBounds.Left, closeUpBounds.Right - MaxCloseUpWidth);
                closeUpBounds = new Rectangle(left, closeUpBounds.Top, MaxCloseUpWidth, closeUpBounds.Height);
            }

            using Bitmap bitmap = new(closeUpBounds.Width, closeUpBounds.Height, PixelFormat.Format24bppRgb);
            using Graphics graphics = Graphics.FromImage(bitmap);
            graphics.CopyFromScreen(closeUpBounds.Location, System.Drawing.Point.Empty, closeUpBounds.Size, CopyPixelOperation.SourceCopy);
            using Bitmap closeUpBitmap = CreatePlannerBitmap(bitmap);
            using MemoryStream imageMemoryStream = new();
            SaveJpeg(closeUpBitmap, imageMemoryStream, 80L);

            return new CompanionScreenCapture
            {
                ImageData = imageMemoryStream.ToArray(),
                Label = $"close-up of the window in use, \"{window.Title}\", for reading and for marks",
                ScreenId = "close-up",
                DeviceName = "",
                IsPrimary = false,
                IsCursorScreen = false,
                PlannerPixelWidth = closeUpBitmap.Width,
                PlannerPixelHeight = closeUpBitmap.Height,
                PixelWidth = closeUpBounds.Width,
                PixelHeight = closeUpBounds.Height,
                LogicalWidth = closeUpBounds.Width,
                LogicalHeight = closeUpBounds.Height,
                DpiX = 96,
                DpiY = 96,
                VirtualLeft = closeUpBounds.Left,
                VirtualTop = closeUpBounds.Top,
                ScaleFactor = 1
            };
        }
        catch (Exception exception)
        {
            TansyWindowsLogger.LogException("WindowsScreenCaptureService.CaptureWindowCloseUp", exception);
            return null;
        }
    }

    private static CompanionScreenCapture? TryCaptureSingleScreen(int screenIndex, Screen screen, Rectangle bounds, bool isCursorScreen)
    {
        try
        {
            DisplayMetrics displayMetrics = GetDisplayMetrics(screen);
            using Bitmap bitmap = new(bounds.Width, bounds.Height, PixelFormat.Format24bppRgb);
            using Graphics graphics = Graphics.FromImage(bitmap);
            graphics.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bounds.Size, CopyPixelOperation.SourceCopy);

            using Bitmap plannerBitmap = CreatePlannerBitmap(bitmap);
            using MemoryStream imageMemoryStream = new();
            // Encode at a moderate JPEG quality to keep upload payloads small — the
            // planner's vision model downsamples internally anyway, so high quality
            // mostly costs bandwidth and round-trip latency.
            SaveJpeg(plannerBitmap, imageMemoryStream, 55L);

            return new CompanionScreenCapture
            {
                ImageData = imageMemoryStream.ToArray(),
                Label = BuildScreenLabel(screenIndex, screen, plannerBitmap, bounds, displayMetrics),
                ScreenId = $"screen{screenIndex + 1}",
                DeviceName = screen.DeviceName,
                IsPrimary = screen.Primary,
                IsCursorScreen = isCursorScreen,
                PlannerPixelWidth = plannerBitmap.Width,
                PlannerPixelHeight = plannerBitmap.Height,
                PixelWidth = bounds.Width,
                PixelHeight = bounds.Height,
                LogicalWidth = displayMetrics.LogicalWidth,
                LogicalHeight = displayMetrics.LogicalHeight,
                DpiX = displayMetrics.DpiX,
                DpiY = displayMetrics.DpiY,
                VirtualLeft = bounds.Left,
                VirtualTop = bounds.Top,
                ScaleFactor = displayMetrics.ScaleFactor
            };
        }
        catch
        {
            return null;
        }
    }

    private static string BuildScreenLabel(int screenIndex, Screen screen, Bitmap plannerBitmap, Rectangle bounds, DisplayMetrics displayMetrics)
    {
        return $"screen{screenIndex + 1} | device {screen.DeviceName} | planner {plannerBitmap.Width}x{plannerBitmap.Height} | " +
            $"physical {bounds.Width}x{bounds.Height} | logical {displayMetrics.LogicalWidth}x{displayMetrics.LogicalHeight} | " +
            $"dpi {displayMetrics.DpiX}x{displayMetrics.DpiY} | scale {displayMetrics.ScaleFactor:0.00} | " +
            $"origin ({bounds.Left},{bounds.Top}) | primary {(screen.Primary ? "yes" : "no")}";
    }

    private static Bitmap CreatePlannerBitmap(Bitmap originalBitmap)
    {
        int longestEdge = Math.Max(originalBitmap.Width, originalBitmap.Height);
        if (longestEdge <= MaxPlannerImageLongestEdge)
        {
            return new Bitmap(originalBitmap);
        }

        double scale = (double)MaxPlannerImageLongestEdge / longestEdge;
        int resizedWidth = Math.Max(1, (int)Math.Round(originalBitmap.Width * scale));
        int resizedHeight = Math.Max(1, (int)Math.Round(originalBitmap.Height * scale));

        Bitmap resizedBitmap = new(resizedWidth, resizedHeight, PixelFormat.Format24bppRgb);
        using Graphics graphics = Graphics.FromImage(resizedBitmap);
        graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
        graphics.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
        graphics.CompositingQuality = System.Drawing.Drawing2D.CompositingQuality.HighQuality;
        graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.HighQuality;
        graphics.DrawImage(originalBitmap, 0, 0, resizedWidth, resizedHeight);
        return resizedBitmap;
    }

    private static void SaveJpeg(Bitmap bitmap, Stream outputStream, long quality)
    {
        ImageCodecInfo? jpegEncoder = ImageCodecInfo.GetImageEncoders()
            .FirstOrDefault(encoder => encoder.FormatID == ImageFormat.Jpeg.Guid);

        if (jpegEncoder is null)
        {
            bitmap.Save(outputStream, ImageFormat.Jpeg);
            return;
        }

        using EncoderParameters encoderParameters = new(1);
        encoderParameters.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
        bitmap.Save(outputStream, jpegEncoder, encoderParameters);
    }

    private static DisplayMetrics GetDisplayMetrics(Screen screen)
    {
        try
        {
            IntPtr monitorHandle = MonitorFromPoint(
                new NativePoint
                {
                    X = screen.Bounds.Left + Math.Max(1, screen.Bounds.Width / 2),
                    Y = screen.Bounds.Top + Math.Max(1, screen.Bounds.Height / 2)
                },
                MonitorDefaulttonearest);

            if (monitorHandle != IntPtr.Zero
                && GetDpiForMonitor(monitorHandle, MonitorDpiType.MdtEffectiveDpi, out uint dpiX, out uint dpiY) == 0
                && dpiX > 0)
            {
                double scaleFactor = dpiX / 96.0;
                return new DisplayMetrics
                {
                    DpiX = dpiX,
                    DpiY = dpiY,
                    ScaleFactor = scaleFactor,
                    LogicalWidth = Math.Max(1, (int)Math.Round(screen.Bounds.Width / scaleFactor)),
                    LogicalHeight = Math.Max(1, (int)Math.Round(screen.Bounds.Height / scaleFactor))
                };
            }
        }
        catch
        {
            // Fall through to the Graphics-based fallback below.
        }

        try
        {
            using Graphics graphics = Graphics.FromHwnd(IntPtr.Zero);
            double scaleFactor = graphics.DpiX / 96.0;
            return new DisplayMetrics
            {
                DpiX = (uint)Math.Round(graphics.DpiX),
                DpiY = (uint)Math.Round(graphics.DpiY),
                ScaleFactor = scaleFactor,
                LogicalWidth = Math.Max(1, (int)Math.Round(screen.Bounds.Width / scaleFactor)),
                LogicalHeight = Math.Max(1, (int)Math.Round(screen.Bounds.Height / scaleFactor))
            };
        }
        catch
        {
            return new DisplayMetrics
            {
                DpiX = 96,
                DpiY = 96,
                ScaleFactor = 1,
                LogicalWidth = screen.Bounds.Width,
                LogicalHeight = screen.Bounds.Height
            };
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(NativePoint point, uint flags);

    [DllImport("Shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, MonitorDpiType dpiType, out uint dpiX, out uint dpiY);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    private sealed class DisplayMetrics
    {
        public required uint DpiX { get; init; }

        public required uint DpiY { get; init; }

        public required double ScaleFactor { get; init; }

        public required int LogicalWidth { get; init; }

        public required int LogicalHeight { get; init; }
    }

    private enum MonitorDpiType
    {
        MdtEffectiveDpi = 0
    }

    private const uint MonitorDefaulttonearest = 2;
}
