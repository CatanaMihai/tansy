using System.Runtime.InteropServices;
using System.Windows.Forms;
using Clicky.Windows.Contracts;
using Clicky.Windows.Infrastructure;
using Clicky.Windows.Models;
using Clicky.Windows.Models.Desktop;
using Clicky.Windows.Services.Desktop.Executors;

namespace Clicky.Windows.Services.Desktop.Interaction;

public sealed class ApplicationInteractionExecutor : IApplicationInteractionExecutor
{
    private readonly IUiAutomationService uiAutomationService;
    private readonly IApplicationWorkflowLibrary applicationWorkflowLibrary;
    private readonly IWindowInventoryService windowInventoryService;
    private readonly TextEntryExecutor textEntryExecutor;

    public ApplicationInteractionExecutor(
        IUiAutomationService uiAutomationService,
        IApplicationWorkflowLibrary applicationWorkflowLibrary,
        IWindowInventoryService windowInventoryService,
        TextEntryExecutor textEntryExecutor)
    {
        this.uiAutomationService = uiAutomationService;
        this.applicationWorkflowLibrary = applicationWorkflowLibrary;
        this.windowInventoryService = windowInventoryService;
        this.textEntryExecutor = textEntryExecutor;
    }

    public async Task<DesktopExecutionResult> ExecuteAsync(
        DesktopAction action,
        DesktopObservation observation,
        CancellationToken cancellationToken)
    {
        WindowInfo? targetWindow = ResolveTargetWindow(action, observation);
        if (targetWindow is null)
        {
            return Fail(action, "i couldn't find the target application window to interact with.");
        }

        SetForegroundWindow(targetWindow.Handle);
        await Task.Delay(250, cancellationToken);

        return action.ActionType switch
        {
            DesktopActionType.open_new_document => await ExecuteWorkflowAsync(action, observation, targetWindow, cancellationToken),
            DesktopActionType.run_app_workflow => await ExecuteWorkflowAsync(action, observation, targetWindow, cancellationToken),
            DesktopActionType.click_visible_target => await InvokeElementAsync(action, observation, targetWindow, cancellationToken),
            DesktopActionType.click_ui_element => await InvokeElementAsync(action, observation, targetWindow, cancellationToken),
            DesktopActionType.select_app_command => await InvokeElementAsync(action, observation, targetWindow, cancellationToken),
            DesktopActionType.interact_with_app => await InvokeElementAsync(action, observation, targetWindow, cancellationToken),
            DesktopActionType.set_focused_text => await SetFocusedTextAsync(action, observation, targetWindow, cancellationToken),
            _ => Fail(action, $"i don't know how to run the app interaction '{action.ActionType}'.")
        };
    }

    private async Task<DesktopExecutionResult> ExecuteWorkflowAsync(
        DesktopAction action,
        DesktopObservation observation,
        WindowInfo targetWindow,
        CancellationToken cancellationToken)
    {
        if (!applicationWorkflowLibrary.TryCreateWorkflow(action, observation, out string workflowName, out IReadOnlyList<ApplicationWorkflowStep> workflowSteps))
        {
            return Fail(action, "i don't have a reliable application workflow for that request yet.");
        }

        List<string> executionTrace = [$"detected workflow {workflowName.Replace('_', ' ')}"];
        UiElementInfo? lastMatchedElement = null;

        foreach (ApplicationWorkflowStep workflowStep in workflowSteps)
        {
            string? workflowStepText = workflowStep.UiAction.Text;
            if (string.IsNullOrWhiteSpace(workflowStepText))
            {
                workflowStepText = action.Text;
            }

            UiActionResult stepResult = await ExecuteUiActionAsync(targetWindow, workflowStep.UiAction, workflowStepText, cancellationToken);

            // For press_keys steps that open palettes/dialogs, wait then verify editable surface is ready.
            // If not yet available, retry once after an additional delay.
            if (stepResult.WasSuccessful
                && workflowStep.UiAction.ActionType == "press_keys"
                && workflowStep.SuccessCheck == "editable_text_surface_present")
            {
                await Task.Delay(600, cancellationToken);
                WindowUiSummary? paletteCheck = RefreshWindowSummary(targetWindow);
                if (paletteCheck is not null && !paletteCheck.HasEditableDocumentSurface)
                {
                    // Retry the key press once — palette may not have opened yet.
                    stepResult = await ExecuteUiActionAsync(targetWindow, workflowStep.UiAction, workflowStepText, cancellationToken);
                    await Task.Delay(400, cancellationToken);
                }
            }

            if (!stepResult.WasSuccessful)
            {
                return new DesktopExecutionResult
                {
                    WasSuccessful = false,
                    SpokenOutcome = $"i couldn't finish the {workflowName.Replace('_', ' ')} workflow.",
                    FailedActionType = action.ActionType.ToString(),
                    FailureReason = stepResult.Message,
                    NeedsRepair = true,
                    VerificationSummary = workflowStep.SuccessCheck,
                    CompletedActionSummaries = executionTrace,
                    CurrentTargetApp = targetWindow.ProcessName,
                    CurrentWorkflowName = workflowName,
                    CurrentUiTarget = stepResult.MatchedElement?.Name
                };
            }

            lastMatchedElement = stepResult.MatchedElement;
            executionTrace.Add(workflowStep.Description);
            await Task.Delay(250, cancellationToken);
        }

        WindowUiSummary? windowUiSummary = RefreshWindowSummary(targetWindow);
        bool workflowVerified = VerifyWorkflow(workflowName, windowUiSummary);
        if (!workflowVerified)
        {
            return new DesktopExecutionResult
            {
                WasSuccessful = false,
                SpokenOutcome = $"i tried the {workflowName.Replace('_', ' ')} workflow, but windows didn't show the expected result yet.",
                FailedActionType = action.ActionType.ToString(),
                FailureReason = "workflow verification failed",
                NeedsRepair = true,
                VerificationSummary = BuildWorkflowVerificationSummary(workflowName, windowUiSummary),
                CompletedActionSummaries = executionTrace,
                CurrentTargetApp = targetWindow.ProcessName,
                CurrentWorkflowName = workflowName,
                CurrentUiTarget = lastMatchedElement?.Name
            };
        }

        executionTrace.Add($"verified {workflowName.Replace('_', ' ')}");
        return new DesktopExecutionResult
        {
            WasSuccessful = true,
            SpokenOutcome = BuildWorkflowSuccessMessage(workflowName, targetWindow),
            VerificationSummary = BuildWorkflowVerificationSummary(workflowName, windowUiSummary),
            CompletedActionSummaries = executionTrace,
            CurrentTargetApp = targetWindow.ProcessName,
            CurrentWorkflowName = workflowName,
            CurrentUiTarget = lastMatchedElement?.Name
        };
    }

    private async Task<DesktopExecutionResult> InvokeElementAsync(
        DesktopAction action,
        DesktopObservation observation,
        WindowInfo targetWindow,
        CancellationToken cancellationToken)
    {
        bool hasClickPoint = TryResolveVirtualClickPoint(action, observation, out int clickX, out int clickY);
        bool isBrowser = IsBrowserWindow(targetWindow);

        // For visible browser page content (videos, thumbnails, tabs, buttons), a
        // screenshot-grounded coordinate click is the correct PRIMARY path. UI
        // Automation on rendered web content is unreliable and often invokes the
        // wrong element, so when the planner gave us coordinates for a browser, we
        // click them directly instead of probing the automation tree first.
        if (isBrowser && hasClickPoint)
        {
            if (TryClickCoordinates(clickX, clickY))
            {
                await Task.Delay(250, cancellationToken);
                ClickyWindowsLogger.Log($"ApplicationInteractionExecutor: browser coordinate click at {clickX},{clickY}.");
                return BuildCoordinateClickResult(action, targetWindow, clickX, clickY);
            }
        }

        UiElementLocator locator = BuildLocator(action, targetWindow);
        UiElementInfo? resolvedElement = uiAutomationService.ResolveElement(targetWindow, locator);

        // Many controls share a name, such as "Play". The planner's point says which one it meant,
        // so a match somewhere else on screen is the wrong control.
        if (action.ActionType == DesktopActionType.click_visible_target
            && hasClickPoint
            && !(resolvedElement is not null && ContainsPoint(resolvedElement, clickX, clickY))
            && TryClickCoordinates(clickX, clickY))
        {
            await Task.Delay(250, cancellationToken);
            return BuildCoordinateClickResult(action, targetWindow, clickX, clickY);
        }

        if (action.ActionType == DesktopActionType.click_visible_target
            && resolvedElement is not null
            && TryClickMatchedElementBounds(resolvedElement))
        {
            await Task.Delay(220, cancellationToken);
            return new DesktopExecutionResult
            {
                WasSuccessful = true,
                SpokenOutcome = $"i clicked {DescribeActionTarget(action)}.",
                VerificationSummary = action.SuccessCheck ?? resolvedElement.Name,
                CompletedActionSummaries = [$"clicked {DescribeActionTarget(action)} using exact ui bounds"],
                CurrentTargetApp = targetWindow.ProcessName,
                CurrentWorkflowName = action.WorkflowName,
                CurrentUiTarget = resolvedElement.Name
            };
        }

        UiActionResult invokeResult = uiAutomationService.InvokeElement(targetWindow, locator);
        if (!invokeResult.WasSuccessful && hasClickPoint)
        {
            bool clickedCoordinates = TryClickCoordinates(clickX, clickY);
            if (clickedCoordinates)
            {
                await Task.Delay(200, cancellationToken);
                invokeResult = new UiActionResult
                {
                    WasSuccessful = true,
                    Message = $"clicked coordinates {clickX},{clickY}.",
                    VerificationHint = "coordinate click"
                };
            }
        }

        if (!invokeResult.WasSuccessful && action.FallbackKeys is { Length: > 0 })
        {
            SendKeys(action.FallbackKeys);
            await Task.Delay(200, cancellationToken);
            invokeResult = new UiActionResult
            {
                WasSuccessful = true,
                Message = $"used fallback keys for {DescribeActionTarget(action)}.",
                VerificationHint = "fallback keyboard path"
            };
        }

        return new DesktopExecutionResult
        {
            WasSuccessful = invokeResult.WasSuccessful,
            SpokenOutcome = invokeResult.WasSuccessful
                ? $"i interacted with {DescribeActionTarget(action)}."
                : $"i couldn't interact with {DescribeActionTarget(action)}.",
            FailedActionType = invokeResult.WasSuccessful ? null : action.ActionType.ToString(),
            FailureReason = invokeResult.WasSuccessful ? null : invokeResult.Message,
            NeedsRepair = !invokeResult.WasSuccessful,
            VerificationSummary = action.SuccessCheck ?? invokeResult.VerificationHint,
            CompletedActionSummaries = invokeResult.WasSuccessful
                ? [$"interacted with {DescribeActionTarget(action)}"]
                : [],
            CurrentTargetApp = targetWindow.ProcessName,
            CurrentWorkflowName = action.WorkflowName,
            CurrentUiTarget = invokeResult.MatchedElement?.Name
                ?? action.Target?.ElementName
                ?? (action.CoordinateX is int x && action.CoordinateY is int y ? $"screen point {x},{y}" : null)
        };
    }

    private async Task<DesktopExecutionResult> SetFocusedTextAsync(
        DesktopAction action,
        DesktopObservation observation,
        WindowInfo targetWindow,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(action.Text))
        {
            return Fail(action, "i need text before i can fill a windows control.");
        }

        if (!string.IsNullOrWhiteSpace(action.Target?.ElementName)
            || !string.IsNullOrWhiteSpace(action.Target?.AutomationId)
            || !string.IsNullOrWhiteSpace(action.Target?.ControlType))
        {
            UiActionResult setTextResult = uiAutomationService.SetElementText(targetWindow, BuildLocator(action, targetWindow), action.Text);
            if (setTextResult.WasSuccessful)
            {
                return new DesktopExecutionResult
                {
                    WasSuccessful = true,
                    SpokenOutcome = $"i entered the text in {targetWindow.ProcessName.ToLowerInvariant()}.",
                    VerificationSummary = action.SuccessCheck ?? "editable_text_surface_present",
                    CompletedActionSummaries = [$"set text value in {targetWindow.ProcessName}"],
                    CurrentTargetApp = targetWindow.ProcessName,
                    CurrentWorkflowName = action.WorkflowName,
                    CurrentUiTarget = setTextResult.MatchedElement?.Name
                };
            }
        }

        DesktopAction fallbackTypeTextAction = new()
        {
            ActionType = DesktopActionType.type_text,
            Target = action.Target,
            Text = action.Text,
            SuccessCheck = action.SuccessCheck
        };

        DesktopExecutionResult textEntryResult = await textEntryExecutor.TypeTextAsync(fallbackTypeTextAction, observation, cancellationToken);
        return new DesktopExecutionResult
        {
            WasSuccessful = textEntryResult.WasSuccessful,
            SpokenOutcome = textEntryResult.SpokenOutcome,
            FailedActionType = textEntryResult.FailedActionType,
            FailureReason = textEntryResult.FailureReason,
            NeedsRepair = textEntryResult.NeedsRepair,
            VerificationSummary = textEntryResult.VerificationSummary,
            CompletedActionSummaries = textEntryResult.WasSuccessful
                ? [$"typed text into {targetWindow.ProcessName}"]
                : [],
            CurrentTargetApp = targetWindow.ProcessName,
            CurrentWorkflowName = action.WorkflowName,
            CurrentUiTarget = action.Target?.ElementName
        };
    }

    private async Task<UiActionResult> ExecuteUiActionAsync(
        WindowInfo targetWindow,
        UiAction uiAction,
        string? actionText,
        CancellationToken cancellationToken)
    {
        return uiAction.ActionType switch
        {
            "invoke_element" => uiAutomationService.InvokeElement(targetWindow, uiAction.Locator ?? new UiElementLocator()),
            "focus_element" => uiAutomationService.FocusElement(targetWindow, uiAction.Locator ?? new UiElementLocator()),
            "set_text_value" => uiAutomationService.SetElementText(targetWindow, uiAction.Locator ?? new UiElementLocator(), actionText ?? uiAction.Text),
            "press_keys" => await ExecuteFallbackShortcutAsync(uiAction.FallbackKeys, cancellationToken),
            "fill_save_dialog" => await ExecuteFillSaveDialogAsync(actionText ?? uiAction.Text, cancellationToken),
            _ => new UiActionResult
            {
                WasSuccessful = false,
                Message = $"unsupported ui action '{uiAction.ActionType}'.",
                VerificationHint = uiAction.ActionType
            }
        };
    }

    private async Task<UiActionResult> ExecuteFillSaveDialogAsync(string? fileName, CancellationToken cancellationToken)
    {
        // Give the Save As dialog time to open before probing the UIA tree.
        await Task.Delay(500, cancellationToken);

        if (string.IsNullOrWhiteSpace(fileName))
        {
            // No filename provided; just press Enter to confirm any already-populated name.
            System.Windows.Forms.SendKeys.SendWait("{ENTER}");
            return new UiActionResult { WasSuccessful = true, Message = "confirmed save dialog with Enter.", VerificationHint = "save_as_dialog_handled" };
        }

        bool handled = uiAutomationService.TryFillSaveAsDialog(fileName);
        if (handled)
        {
            return new UiActionResult { WasSuccessful = true, Message = $"filled save dialog with '{fileName}'.", VerificationHint = "save_as_dialog_handled" };
        }

        // Dialog may not have opened yet — retry once after another short wait.
        await Task.Delay(600, cancellationToken);
        handled = uiAutomationService.TryFillSaveAsDialog(fileName);
        return new UiActionResult
        {
            WasSuccessful = handled,
            Message = handled ? $"filled save dialog with '{fileName}' on retry." : "save dialog was not found after waiting.",
            VerificationHint = "save_as_dialog_handled"
        };
    }

    private static async Task<UiActionResult> ExecuteFallbackShortcutAsync(string[] keys, CancellationToken cancellationToken)
    {
        if (keys.Length == 0)
        {
            return new UiActionResult
            {
                WasSuccessful = false,
                Message = "no fallback shortcut was configured.",
                VerificationHint = "missing shortcut"
            };
        }

        SendKeys(keys);
        await Task.Delay(180, cancellationToken);
        return new UiActionResult
        {
            WasSuccessful = true,
            Message = $"sent fallback shortcut {string.Join(" + ", keys)}.",
            VerificationHint = "fallback keyboard path"
        };
    }

    private static void SendKeys(string[] keys)
    {
        string sendKeysExpression = string.Concat(keys.Select(ConvertKeyToSendKeysToken));
        System.Windows.Forms.SendKeys.SendWait(sendKeysExpression);
    }

    private static string ConvertKeyToSendKeysToken(string key)
    {
        return key.ToLowerInvariant() switch
        {
            "ctrl" => "^",
            "shift" => "+",
            "alt" => "%",
            "enter" or "return" => "{ENTER}",
            "tab" => "{TAB}",
            "esc" or "escape" => "{ESC}",
            "pagedown" or "page_down" or "pgdn" => "{PGDN}",
            "pageup" or "page_up" or "pgup" => "{PGUP}",
            "space" => " ",
            "down" => "{DOWN}",
            "up" => "{UP}",
            "left" => "{LEFT}",
            "right" => "{RIGHT}",
            "home" => "{HOME}",
            "end" => "{END}",
            _ => key
        };
    }

    private static string BuildWorkflowSuccessMessage(string workflowName, WindowInfo targetWindow)
    {
        return workflowName switch
        {
            "word_new_document" => "i created a new word document.",
            "notepad_new_document" => "i opened a fresh notepad document.",
            "browser_new_tab" => "i opened a new browser tab.",
            "outlook_new_email_draft" => "i opened a new outlook email draft.",
            "outlook_new_calendar_event" => "i opened a new outlook calendar event draft.",
            "outlook_fill_email_fields" => "i filled the outlook email fields.",
            "outlook_fill_calendar_fields" => "i filled the outlook calendar fields.",
            "whatsapp_open_chat" => "i opened the whatsapp chat.",
            "vscode_quick_open" => "i opened visual studio code quick open.",
            "save_file" => "i saved the file.",
            "save_file_as" => "i saved the file with the new name.",
            "close_file" => "i closed the file.",
            _ => $"i completed the {workflowName.Replace('_', ' ')} workflow in {targetWindow.ProcessName.ToLowerInvariant()}."
        };
    }

    private static bool VerifyWorkflow(string workflowName, WindowUiSummary? windowUiSummary)
    {
        if (windowUiSummary is null)
        {
            return false;
        }

        return workflowName switch
        {
            "word_new_document" => windowUiSummary.HasEditableDocumentSurface
                || windowUiSummary.KnownWorkflowStates.Any(state =>
                    string.Equals(state, "word_document_surface_present", StringComparison.OrdinalIgnoreCase)),
            "notepad_new_document" => windowUiSummary.HasEditableDocumentSurface,
            "browser_new_tab" => windowUiSummary.HasAddressBar || windowUiSummary.HasNewTabControl,
            "outlook_new_email_draft" => windowUiSummary.HasEditableDocumentSurface,
            "outlook_new_calendar_event" => windowUiSummary.HasEditableDocumentSurface,
            "outlook_fill_email_fields" => windowUiSummary.HasEditableDocumentSurface,
            "outlook_fill_calendar_fields" => windowUiSummary.HasEditableDocumentSurface,
            "whatsapp_open_chat" => windowUiSummary.TopLevelActionableElements.Count > 0,
            "vscode_quick_open" => windowUiSummary.HasEditableDocumentSurface,
            "save_file" or "save_file_as" or "close_file" => true,
            _ => windowUiSummary.TopLevelActionableElements.Count > 0
        };
    }

    private static string BuildWorkflowVerificationSummary(string workflowName, WindowUiSummary? windowUiSummary)
    {
        if (windowUiSummary is null)
        {
            return $"windows did not expose a ui summary after {workflowName.Replace('_', ' ')}.";
        }

        return workflowName switch
        {
            "word_new_document" => windowUiSummary.HasEditableDocumentSurface
                ? "word now shows an editable document surface."
                : "word still does not show an editable document surface.",
            "notepad_new_document" => windowUiSummary.HasEditableDocumentSurface
                ? "notepad shows an editable text surface."
                : "notepad did not show an editable text surface yet.",
            "browser_new_tab" => windowUiSummary.HasAddressBar
                ? "the browser address bar is ready."
                : "the browser did not show an address bar ready state.",
            "outlook_new_email_draft" => windowUiSummary.HasEditableDocumentSurface
                ? "outlook shows an editable message draft surface."
                : "outlook did not show an editable email draft surface yet.",
            "outlook_new_calendar_event" => windowUiSummary.HasEditableDocumentSurface
                ? "outlook shows an editable calendar event surface."
                : "outlook did not show an editable calendar event surface yet.",
            "vscode_quick_open" => windowUiSummary.HasEditableDocumentSurface
                ? "visual studio code shows an editable quick open input."
                : "visual studio code did not expose the quick open input yet.",
            _ => string.Join(", ", windowUiSummary.KnownWorkflowStates)
        };
    }

    private WindowUiSummary? RefreshWindowSummary(WindowInfo targetWindow)
    {
        WindowInfo? refreshedWindow = windowInventoryService.GetOpenWindows()
            .FirstOrDefault(windowInfo => windowInfo.Handle == targetWindow.Handle)
            ?? windowInventoryService.GetOpenWindows().FirstOrDefault(windowInfo =>
                windowInfo.ProcessName.Equals(targetWindow.ProcessName, StringComparison.OrdinalIgnoreCase));

        return refreshedWindow is null ? null : uiAutomationService.CaptureWindowSummary(refreshedWindow);
    }

    private static UiElementLocator BuildLocator(DesktopAction action, WindowInfo targetWindow)
    {
        return new UiElementLocator
        {
            AppName = action.Target?.AppName ?? targetWindow.ProcessName,
            WindowTitle = action.Target?.WindowTitle ?? targetWindow.Title,
            AncestorWindowTitle = action.Target?.AncestorWindowTitle ?? targetWindow.Title,
            ElementName = action.Target?.ElementName ?? action.AppCommandName ?? "",
            AutomationId = action.Target?.AutomationId ?? "",
            ControlType = action.Target?.ControlType ?? "",
            AllowPartialNameMatch = true
        };
    }

    private static string DescribeActionTarget(DesktopAction action)
    {
        return action.Target?.ElementName
            ?? action.Target?.AutomationId
            ?? action.AppCommandName
            ?? (action.CoordinateX is int x && action.CoordinateY is int y ? $"screen point {x},{y}" : null)
            ?? action.Target?.AppName
            ?? "the application";
    }

    private static bool TryResolveVirtualClickPoint(
        DesktopAction action,
        DesktopObservation observation,
        out int virtualX,
        out int virtualY)
    {
        virtualX = 0;
        virtualY = 0;

        if (action.CoordinateX is not int screenshotX || action.CoordinateY is not int screenshotY)
        {
            return false;
        }

        IReadOnlyList<CompanionScreenCapture> screens = observation.ScreenCaptures;

        CompanionScreenCapture? screen = null;
        if (action.CoordinateScreenNumber is int screenNumber)
        {
            if (screenNumber >= 1 && screenNumber <= screens.Count)
            {
                screen = screens[screenNumber - 1];
            }
            else if (screenNumber >= 0 && screenNumber < screens.Count)
            {
                screen = screens[screenNumber];
            }
        }

        screen ??= screens.FirstOrDefault(s => s.ScreenId.Equals($"screen{action.CoordinateScreenNumber}", StringComparison.OrdinalIgnoreCase));
        screen ??= screens.FirstOrDefault(s => s.IsCursorScreen) ?? screens.FirstOrDefault();

        if (screen is null)
        {
            // No screen metadata; assume the coordinates are already absolute.
            virtualX = screenshotX;
            virtualY = screenshotY;
            return true;
        }

        int physicalX = ConvertPlannerPixelToPhysicalPixel(
            screenshotX,
            screen.PlannerPixelWidth,
            screen.PixelWidth);

        int physicalY = ConvertPlannerPixelToPhysicalPixel(
            screenshotY,
            screen.PlannerPixelHeight,
            screen.PixelHeight);

        virtualX = (int)Math.Round(screen.VirtualLeft) + physicalX;
        virtualY = (int)Math.Round(screen.VirtualTop) + physicalY;
        ClickyWindowsLogger.Log(
            $"ApplicationInteractionExecutor: mapped planner point {screenshotX},{screenshotY} on {screen.ScreenId} " +
            $"(device={screen.DeviceName}, planner={screen.PlannerPixelWidth}x{screen.PlannerPixelHeight}, " +
            $"physical={screen.PixelWidth}x{screen.PixelHeight}, logical={screen.LogicalWidth}x{screen.LogicalHeight}, " +
            $"dpi={screen.DpiX}x{screen.DpiY}, scale={screen.ScaleFactor:0.00}, origin={screen.VirtualLeft},{screen.VirtualTop}) " +
            $"to physical point {virtualX},{virtualY}.");
        return true;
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

    private static bool IsBrowserWindow(WindowInfo window)
    {
        string processName = window.ProcessName.ToLowerInvariant();
        return processName.Contains("chrome")
            || processName.Contains("msedge")
            || processName.Contains("edge")
            || processName.Contains("brave")
            || processName.Contains("firefox")
            || processName.Contains("opera")
            || processName.Contains("vivaldi");
    }

    private static DesktopExecutionResult BuildCoordinateClickResult(
        DesktopAction action,
        WindowInfo targetWindow,
        int clickX,
        int clickY)
    {
        return new DesktopExecutionResult
        {
            WasSuccessful = true,
            SpokenOutcome = $"i clicked {DescribeActionTarget(action)}.",
            VerificationSummary = action.SuccessCheck ?? "coordinate click on visible content",
            CompletedActionSummaries = [$"clicked {DescribeActionTarget(action)} at {clickX},{clickY}"],
            CurrentTargetApp = targetWindow.ProcessName,
            CurrentWorkflowName = action.WorkflowName,
            CurrentUiTarget = action.Target?.ElementName ?? $"screen point {clickX},{clickY}"
        };
    }

    private static bool ContainsPoint(UiElementInfo element, int x, int y) =>
        x >= element.BoundsLeft
        && x <= element.BoundsLeft + element.BoundsWidth
        && y >= element.BoundsTop
        && y <= element.BoundsTop + element.BoundsHeight;

    private static bool TryClickMatchedElementBounds(UiElementInfo matchedElement)
    {
        if (matchedElement.BoundsWidth <= 0 || matchedElement.BoundsHeight <= 0)
        {
            return false;
        }

        int centerX = (int)Math.Round(matchedElement.BoundsLeft + (matchedElement.BoundsWidth / 2.0));
        int centerY = (int)Math.Round(matchedElement.BoundsTop + (matchedElement.BoundsHeight / 2.0));
        return TryClickCoordinates(centerX, centerY);
    }

    private static bool TryClickCoordinates(int virtualX, int virtualY)
    {
        try
        {
            // Use the raw Win32 SetCursorPos (physical pixels under Per-Monitor-V2)
            // rather than System.Windows.Forms.Cursor.Position, which applies its own
            // DPI translation and overshoots on scaled monitors.
            SetCursorPos(virtualX, virtualY);
            ClickyWindowsLogger.Log($"ApplicationInteractionExecutor: SetCursorPos to physical {virtualX},{virtualY}.");
            mouse_event(MouseeventfLeftdown, 0, 0, 0, UIntPtr.Zero);
            mouse_event(MouseeventfLeftup, 0, 0, 0, UIntPtr.Zero);
            return true;
        }
        catch (Exception exception)
        {
            ClickyWindowsLogger.LogException("ApplicationInteractionExecutor.TryClickCoordinates", exception);
            return false;
        }
    }

    private static WindowInfo? ResolveTargetWindow(DesktopAction action, DesktopObservation observation)
    {
        if (action.Target?.WindowHandleHint is long windowHandleHint)
        {
            WindowInfo? hintedWindow = observation.OpenWindows.FirstOrDefault(windowInfo => windowInfo.Handle == new IntPtr(windowHandleHint));
            if (hintedWindow is not null)
            {
                return hintedWindow;
            }
        }

        string[] candidateNames =
        [
            action.Target?.AppName ?? "",
            action.Target?.WindowTitle ?? "",
            action.Target?.ProcessName ?? "",
            observation.TaskMemory?.ActiveAppName ?? "",
            observation.ForegroundWindow?.ProcessName ?? ""
        ];

        foreach (string candidateName in candidateNames.Where(candidateName => !string.IsNullOrWhiteSpace(candidateName)))
        {
            WindowInfo? matchedWindow = observation.OpenWindows.FirstOrDefault(windowInfo =>
                windowInfo.ProcessName.Contains(candidateName, StringComparison.OrdinalIgnoreCase)
                || windowInfo.Title.Contains(candidateName, StringComparison.OrdinalIgnoreCase));

            if (matchedWindow is not null)
            {
                return matchedWindow;
            }
        }

        return observation.ForegroundWindow;
    }

    private static DesktopExecutionResult Fail(DesktopAction action, string message)
    {
        return new DesktopExecutionResult
        {
            WasSuccessful = false,
            SpokenOutcome = message,
            FailedActionType = action.ActionType.ToString(),
            FailureReason = message,
            NeedsRepair = true
        };
    }

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern void mouse_event(uint dwFlags, uint dx, uint dy, uint dwData, UIntPtr dwExtraInfo);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    private const uint MouseeventfLeftdown = 0x0002;
    private const uint MouseeventfLeftup = 0x0004;
}
