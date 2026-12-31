using System.Windows.Automation;
using Tansy.Windows.Infrastructure;
using Tansy.Windows.Models.Desktop;

namespace Tansy.Windows.Services.Desktop.Executors;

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

        WindowInfo? targetWindow = WindowFinder.Find(action.Target, observation);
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

        if (!WindowActivator.BringToFront(targetWindow.Handle))
        {
            return Fail(action, $"windows didn't let me bring '{targetWindow.Title}' to the front, so i typed nothing.");
        }

        await Task.Delay(100, cancellationToken);

        bool typedViaAutomation = TryTypeViaUIAutomation(targetWindow, text);
        if (typedViaAutomation)
        {
            return Success($"typed the text into {targetWindow.ProcessName.ToLowerInvariant()}.");
        }

        bool typedViaClipboard = await TryTypeViaClipboardAsync(targetWindow, text, cancellationToken);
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
                TansyWindowsLogger.Log($"TextEntryExecutor: typed via UI Automation ValuePattern.");
                return true;
            }

            return false;
        }
        catch (Exception ex)
        {
            TansyWindowsLogger.LogException("TextEntryExecutor.TryTypeViaUIAutomation", ex);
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

    private static async Task<bool> TryTypeViaClipboardAsync(WindowInfo targetWindow, string text, CancellationToken cancellationToken)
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

            bool wasPasted = WindowActivator.IsInFront(targetWindow.Handle) && KeyboardInput.TryPress("ctrl", "v");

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

            TansyWindowsLogger.Log($"TextEntryExecutor: pasted via clipboard = {wasPasted}.");
            return wasPasted;
        }
        catch (Exception ex)
        {
            TansyWindowsLogger.LogException("TextEntryExecutor.TryTypeViaClipboardAsync", ex);
            return false;
        }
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
}
