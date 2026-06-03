using System.Runtime.InteropServices;
using System.Windows.Automation;
using Clicky.Windows.Infrastructure;
using Clicky.Windows.Models.Desktop;

namespace Clicky.Windows.Services.Desktop.Executors;

public sealed class TextEntryExecutor
{
    public async Task<DesktopExecutionResult> TypeTextAsync(
        DesktopAction action,
        DesktopObservation observation,
        CancellationToken cancellationToken)
    {
        string text = action.Text ?? "";
        if (string.IsNullOrEmpty(text))
        {
            return Fail(action, "no text was provided to type.");
        }

        WindowInfo? targetWindow = FindTargetWindow(action, observation);
        if (targetWindow is null)
        {
            return new DesktopExecutionResult
            {
                WasSuccessful = false,
                SpokenOutcome = "i couldn't find the target window to type into.",
                FailedActionType = action.ActionType.ToString(),
                FailureReason = "no matching window found",
                NeedsRepair = true
            };
        }

        SetForegroundWindow(targetWindow.Handle);
        await Task.Delay(200, cancellationToken);

        bool typedViaAutomation = TryTypeViaUIAutomation(targetWindow, text);
        if (typedViaAutomation)
        {
            return Success($"typed the text into {targetWindow.ProcessName.ToLowerInvariant()}.");
        }

        bool typedViaClipboard = await TryTypeViaClipboardAsync(text, cancellationToken);
        if (typedViaClipboard)
        {
            return Success($"pasted the text into {targetWindow.ProcessName.ToLowerInvariant()}.");
        }

        return Fail(action, $"i couldn't type into {targetWindow.ProcessName.ToLowerInvariant()}. the target may not support text input.");
    }

    private static bool TryTypeViaUIAutomation(WindowInfo targetWindow, string text)
    {
        try
        {
            AutomationElement windowElement = AutomationElement.FromHandle(targetWindow.Handle);

            AutomationElement? focusedElement = GetFocusedEditElement(windowElement);
            if (focusedElement is null)
            {
                return false;
            }

            if (focusedElement.TryGetCurrentPattern(ValuePattern.Pattern, out object patternObject)
                && patternObject is ValuePattern valuePattern)
            {
                if (valuePattern.Current.IsReadOnly)
                {
                    return false;
                }

                valuePattern.SetValue(text);
                ClickyWindowsLogger.Log($"TextEntryExecutor: typed via UI Automation ValuePattern.");
                return true;
            }

            return false;
        }
        catch (Exception ex)
        {
            ClickyWindowsLogger.LogException("TextEntryExecutor.TryTypeViaUIAutomation", ex);
            return false;
        }
    }

    private static AutomationElement? GetFocusedEditElement(AutomationElement windowElement)
    {
        try
        {
            AutomationElement? focused = AutomationElement.FocusedElement;
            if (focused is not null && IsEditableElement(focused))
            {
                return focused;
            }

            Condition editCondition = new PropertyCondition(
                AutomationElement.ControlTypeProperty, ControlType.Edit);
            AutomationElement? editElement = windowElement.FindFirst(TreeScope.Descendants, editCondition);
            if (editElement is not null && IsEditableElement(editElement))
            {
                editElement.SetFocus();
                return editElement;
            }

            Condition documentCondition = new PropertyCondition(
                AutomationElement.ControlTypeProperty, ControlType.Document);
            return windowElement.FindFirst(TreeScope.Descendants, documentCondition);
        }
        catch
        {
            return null;
        }
    }

    private static bool IsEditableElement(AutomationElement element)
    {
        try
        {
            return element.TryGetCurrentPattern(ValuePattern.Pattern, out _);
        }
        catch
        {
            return false;
        }
    }

    private static async Task<bool> TryTypeViaClipboardAsync(string text, CancellationToken cancellationToken)
    {
        try
        {
            string? previousClipboard = null;

            await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
            {
                try
                {
                    previousClipboard = System.Windows.Clipboard.ContainsText()
                        ? System.Windows.Clipboard.GetText()
                        : null;
                    System.Windows.Clipboard.SetText(text);
                }
                catch
                {
                    // clipboard may be locked
                }
            });

            await Task.Delay(100, cancellationToken);

            keybd_event(VkControl, 0, 0, UIntPtr.Zero);
            keybd_event(VkV, 0, 0, UIntPtr.Zero);
            keybd_event(VkV, 0, KeyeventfKeyup, UIntPtr.Zero);
            keybd_event(VkControl, 0, KeyeventfKeyup, UIntPtr.Zero);

            await Task.Delay(200, cancellationToken);

            if (previousClipboard is not null)
            {
                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    try
                    {
                        System.Windows.Clipboard.SetText(previousClipboard);
                    }
                    catch
                    {
                        // best effort restore
                    }
                });
            }

            ClickyWindowsLogger.Log("TextEntryExecutor: pasted via clipboard.");
            return true;
        }
        catch (Exception ex)
        {
            ClickyWindowsLogger.LogException("TextEntryExecutor.TryTypeViaClipboardAsync", ex);
            return false;
        }
    }

    private static WindowInfo? FindTargetWindow(DesktopAction action, DesktopObservation observation)
    {
        string appName = action.Target?.AppName ?? action.Target?.WindowTitle ?? action.Target?.ProcessName ?? "";

        if (string.IsNullOrWhiteSpace(appName))
        {
            return observation.ForegroundWindow;
        }

        return observation.OpenWindows.FirstOrDefault(w =>
            w.ProcessName.Contains(appName, StringComparison.OrdinalIgnoreCase)
            || w.Title.Contains(appName, StringComparison.OrdinalIgnoreCase));
    }

    private static DesktopExecutionResult Success(string message) =>
        new() { WasSuccessful = true, SpokenOutcome = message };

    private static DesktopExecutionResult Fail(DesktopAction action, string message) =>
        new()
        {
            WasSuccessful = false,
            SpokenOutcome = message,
            FailedActionType = action.ActionType.ToString(),
            FailureReason = message,
            NeedsRepair = false
        };

    private const byte VkControl = 0x11;
    private const byte VkV = 0x56;
    private const uint KeyeventfKeyup = 0x0002;

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);
}
