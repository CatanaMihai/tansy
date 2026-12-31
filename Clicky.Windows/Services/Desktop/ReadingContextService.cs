using System.Windows.Automation;
using System.Windows.Automation.Text;
using Clicky.Windows.Contracts;
using Clicky.Windows.Infrastructure;
using Clicky.Windows.Models;
using Clicky.Windows.Models.Desktop;

namespace Clicky.Windows.Services.Desktop;

public sealed class ReadingContextService(IScreenCaptureService screenCaptureService) : IReadingContextService
{
    private const int MaximumSelectedTextLength = 4000;
    private const int MaximumTextUnderMouseLength = 1200;
    private const int MaximumVisibleTextLength = 7000;

    // Some apps answer accessibility requests very slowly. Clicky would rather rely on the
    // screenshot than keep the user waiting.
    private static readonly TimeSpan MaximumTextCaptureTime = TimeSpan.FromMilliseconds(1200);

    public async Task<ReadingContext> CaptureAsync(DesktopObservation observation, CancellationToken cancellationToken)
    {
        WindowInfo? window = FindWindowBeingUsed(observation);
        if (window is null)
        {
            return new ReadingContext();
        }

        System.Drawing.Point mousePosition = System.Windows.Forms.Cursor.Position;
        CapturedText capturedText = new();
        Task textCaptureTask = Task.Run(() => CaptureText(window, mousePosition, capturedText), cancellationToken);
        CompanionScreenCapture? closeUp = await Task.Run(() => screenCaptureService.CaptureWindowCloseUp(window), cancellationToken);
        await Task.WhenAny(textCaptureTask, Task.Delay(MaximumTextCaptureTime, cancellationToken));
        cancellationToken.ThrowIfCancellationRequested();

        return new ReadingContext
        {
            Window = window,
            CloseUp = closeUp,
            SelectedText = capturedText.SelectedText,
            TextUnderMouse = capturedText.TextUnderMouse,
            VisibleText = capturedText.VisibleText,
            PageUrl = capturedText.PageUrl,
            MousePosition = DescribeMousePosition(observation.ScreenCaptures, mousePosition)
        };
    }

    // Clicky's own window is in front after a typed request, but the user is asking about the
    // window behind it. Open windows are listed from front to back.
    private static WindowInfo? FindWindowBeingUsed(DesktopObservation observation)
    {
        bool IsUserWindow(WindowInfo window) =>
            window.ProcessId != Environment.ProcessId
            && !window.IsMinimized
            && window.Width > 200
            && window.Height > 150
            && window.Title is not ("Program Manager" or "Windows Input Experience");

        return observation.ForegroundWindow is { } foregroundWindow && IsUserWindow(foregroundWindow)
            ? foregroundWindow
            : observation.OpenWindows.FirstOrDefault(IsUserWindow);
    }

    private static string DescribeMousePosition(IReadOnlyList<CompanionScreenCapture> screenCaptures, System.Drawing.Point mousePosition)
    {
        foreach (CompanionScreenCapture screenCapture in screenCaptures)
        {
            double offsetX = mousePosition.X - screenCapture.VirtualLeft;
            double offsetY = mousePosition.Y - screenCapture.VirtualTop;
            if (offsetX >= 0 && offsetX < screenCapture.PixelWidth && offsetY >= 0 && offsetY < screenCapture.PixelHeight)
            {
                int plannerX = (int)(offsetX * screenCapture.PlannerPixelWidth / screenCapture.PixelWidth);
                int plannerY = (int)(offsetY * screenCapture.PlannerPixelHeight / screenCapture.PixelHeight);
                return $"{plannerX},{plannerY} on {screenCapture.ScreenId}";
            }
        }

        return "";
    }

    // Fills in each part as it is found, so a timeout still keeps the most important ones.
    private static void CaptureText(WindowInfo window, System.Drawing.Point mousePosition, CapturedText capturedText)
    {
        try
        {
            AutomationElement focusedElement = AutomationElement.FocusedElement;
            if (focusedElement.Current.ProcessId == window.ProcessId)
            {
                capturedText.SelectedText = ReadSelection(FindTextPattern(focusedElement));
            }
        }
        catch (Exception exception)
        {
            ClickyWindowsLogger.Log($"ReadingContextService: could not read the selection: {exception.Message}");
        }

        try
        {
            AutomationElement? document = AutomationElement.FromHandle(window.Handle).FindFirst(
                TreeScope.Descendants,
                new AndCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Document),
                    new PropertyCondition(AutomationElement.IsOffscreenProperty, false)));
            if (document is null)
            {
                return;
            }

            if (document.TryGetCurrentPattern(ValuePattern.Pattern, out object valuePattern))
            {
                string documentValue = ((ValuePattern)valuePattern).Current.Value;
                capturedText.PageUrl = Uri.IsWellFormedUriString(documentValue, UriKind.Absolute) ? documentValue : "";
            }

            if (!document.TryGetCurrentPattern(TextPattern.Pattern, out object textPatternObject))
            {
                return;
            }

            TextPattern textPattern = (TextPattern)textPatternObject;
            if (capturedText.SelectedText.Length == 0)
            {
                capturedText.SelectedText = ReadSelection(textPattern);
            }

            capturedText.VisibleText = string.Join(
                Environment.NewLine,
                textPattern.GetVisibleRanges().Select(visibleRange => visibleRange.GetText(MaximumVisibleTextLength)));
            if (capturedText.VisibleText.Length > MaximumVisibleTextLength)
            {
                capturedText.VisibleText = capturedText.VisibleText[..MaximumVisibleTextLength];
            }

            System.Windows.Point mousePoint = new(mousePosition.X, mousePosition.Y);
            if (document.Current.BoundingRectangle.Contains(mousePoint))
            {
                TextPatternRange rangeUnderMouse = textPattern.RangeFromPoint(mousePoint);
                rangeUnderMouse.ExpandToEnclosingUnit(TextUnit.Paragraph);
                capturedText.TextUnderMouse = rangeUnderMouse.GetText(MaximumTextUnderMouseLength).Trim();
            }
        }
        catch (Exception exception)
        {
            ClickyWindowsLogger.Log($"ReadingContextService: could not read the page text: {exception.Message}");
        }
    }

    // Text usually belongs to a parent of the exact element that has focus.
    private static TextPattern? FindTextPattern(AutomationElement element)
    {
        AutomationElement? currentElement = element;
        for (int depth = 0; depth < 6 && currentElement is not null; depth += 1)
        {
            if (currentElement.TryGetCurrentPattern(TextPattern.Pattern, out object textPattern))
            {
                return (TextPattern)textPattern;
            }

            currentElement = TreeWalker.ControlViewWalker.GetParent(currentElement);
        }

        return null;
    }

    private static string ReadSelection(TextPattern? textPattern) =>
        textPattern is null || textPattern.SupportedTextSelection == SupportedTextSelection.None
            ? ""
            : string.Join(" ", textPattern.GetSelection().Select(selectedRange => selectedRange.GetText(MaximumSelectedTextLength))).Trim();

    private sealed class CapturedText
    {
        public volatile string SelectedText = "";
        public volatile string TextUnderMouse = "";
        public volatile string VisibleText = "";
        public volatile string PageUrl = "";
    }
}
