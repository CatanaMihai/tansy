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

    // Writes code at a given line of an editor. Nothing is written without knowing where, because
    // code pasted into a terminal runs and code pasted into a chat may be sent.
    public async Task<DesktopExecutionResult> WriteCodeAsync(
        DesktopAction action,
        DesktopObservation observation,
        CancellationToken cancellationToken)
    {
        // Spaces and empty lines at the start are part of the code.
        string code = (action.Text ?? "").TrimEnd('\r', '\n').ReplaceLineEndings();
        if (string.IsNullOrWhiteSpace(code))
        {
            return Fail(action, "there was no code to write.");
        }

        WindowInfo? window = WindowFinder.Find(action.Target, observation);
        if (window is null || window.ProcessId == Environment.ProcessId)
        {
            return Fail(action, "i couldn't find the editor to write in.");
        }

        if (TerminalProcessNames.Contains(window.ProcessName))
        {
            return Fail(action, "that is a terminal, where code would run straight away, so i wrote nothing.");
        }

        if (!WindowActivator.BringToFront(window.Handle))
        {
            return Fail(action, $"windows didn't let me bring '{window.Title}' to the front, so i wrote nothing.");
        }

        await Task.Delay(100, cancellationToken);
        if (!await EditorCaret.PlaceAsync(action, window, observation.ScreenCaptures, cancellationToken))
        {
            return Fail(action, "i couldn't get to that line, so i wrote nothing. a dialog may be open in the editor, or a terminal may have the keyboard. otherwise give the line number, or the coordinates of the line.");
        }

        string text = EditorCaret.IsAboveFirstLine(action) ? code + Environment.NewLine : action.ReplacesLine ? code : Environment.NewLine + code;
        return await TryTypeViaClipboardAsync(window, text, cancellationToken)
            ? Success($"wrote {code.Split(Environment.NewLine).Length} line(s) of code.")
            : Fail(action, "i couldn't paste the code.");
    }

    private static readonly HashSet<string> TerminalProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "WindowsTerminal", "cmd", "powershell", "pwsh", "conhost", "OpenConsole", "mintty", "wsl", "putty", "alacritty", "wezterm-gui"
    };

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
                // Setting the value replaces everything that is there, so only an empty field gets it.
                if (valuePattern.Current.IsReadOnly || !string.IsNullOrEmpty(valuePattern.Current.Value))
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
        System.Windows.IDataObject? previousContent = await ReplaceClipboardAsync(text);
        if (previousContent is null)
        {
            // Another program has the clipboard. Pasting now would put the user's last copy there.
            return false;
        }

        try
        {
            await Task.Delay(100, cancellationToken);
            bool wasPasted = WindowActivator.IsInFront(targetWindow.Handle) && KeyboardInput.TryPress("ctrl", "v");
            // The app reads the clipboard in its own time.
            await Task.Delay(400, CancellationToken.None);
            TansyWindowsLogger.Log($"TextEntryExecutor: pasted via clipboard = {wasPasted}.");
            return wasPasted;
        }
        finally
        {
            await RestoreClipboardAsync(previousContent);
        }
    }

    // Returns a copy of what was there, or null when the text could not be put on the clipboard.
    private static async Task<System.Windows.IDataObject?> ReplaceClipboardAsync(string text) =>
        await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
        {
            try
            {
                System.Windows.DataObject previousContent = new();
                if (System.Windows.Clipboard.ContainsText())
                {
                    previousContent.SetText(System.Windows.Clipboard.GetText());
                }
                if (System.Windows.Clipboard.ContainsImage() && System.Windows.Clipboard.GetImage() is { } image)
                {
                    previousContent.SetImage(image);
                }
                if (System.Windows.Clipboard.ContainsFileDropList())
                {
                    previousContent.SetFileDropList(System.Windows.Clipboard.GetFileDropList());
                }

                System.Windows.Clipboard.SetText(text);
                return previousContent;
            }
            catch (Exception exception)
            {
                TansyWindowsLogger.LogException("TextEntryExecutor.ReplaceClipboardAsync", exception);
                return null;
            }
        });

    private static async Task RestoreClipboardAsync(System.Windows.IDataObject previousContent) =>
        await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
        {
            try
            {
                if (previousContent.GetFormats().Length > 0)
                {
                    System.Windows.Clipboard.SetDataObject(previousContent, copy: true);
                }
                else
                {
                    System.Windows.Clipboard.Clear();
                }
            }
            catch (Exception exception)
            {
                TansyWindowsLogger.LogException("TextEntryExecutor.RestoreClipboardAsync", exception);
            }
        });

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
