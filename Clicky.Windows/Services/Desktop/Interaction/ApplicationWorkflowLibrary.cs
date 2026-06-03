using Clicky.Windows.Contracts;
using Clicky.Windows.Models.Desktop;

namespace Clicky.Windows.Services.Desktop.Interaction;

public sealed class ApplicationWorkflowLibrary : IApplicationWorkflowLibrary
{
    public bool TryCreateWorkflow(
        DesktopAction action,
        DesktopObservation observation,
        out string workflowName,
        out IReadOnlyList<ApplicationWorkflowStep> workflowSteps)
    {
        string appName = ResolveAppName(action, observation);
        string requestedWorkflowName = action.WorkflowName
            ?? action.Target?.AppWorkflowName
            ?? action.AppCommandName
            ?? "";
        string normalizedWorkflowName = NormalizeWorkflowName(requestedWorkflowName);

        if (action.ActionType == DesktopActionType.open_new_document
            || requestedWorkflowName.Contains("new_document", StringComparison.OrdinalIgnoreCase)
            || requestedWorkflowName.Contains("blank document", StringComparison.OrdinalIgnoreCase))
        {
            if (appName.Contains("word", StringComparison.OrdinalIgnoreCase))
            {
                workflowName = "word_new_document";
                workflowSteps =
                [
                    new ApplicationWorkflowStep
                    {
                        Description = "clicked blank document",
                        SuccessCheck = "word_document_surface_present",
                        UiAction = new UiAction
                        {
                            ActionType = "invoke_element",
                            Locator = new UiElementLocator
                            {
                                AppName = appName,
                                ElementName = "Blank document",
                                AllowPartialNameMatch = true
                            },
                            FallbackKeys = ["^n"]
                        }
                    }
                ];
                return true;
            }

            if (appName.Contains("notepad", StringComparison.OrdinalIgnoreCase))
            {
                workflowName = "notepad_new_document";
                workflowSteps =
                [
                    new ApplicationWorkflowStep
                    {
                        Description = "opened a fresh notepad document",
                        SuccessCheck = "editable_text_surface_present",
                        UiAction = new UiAction
                        {
                            ActionType = "press_keys",
                            FallbackKeys = ["^n"]
                        }
                    }
                ];
                return true;
            }

            if (appName.Contains("outlook", StringComparison.OrdinalIgnoreCase)
                && (normalizedWorkflowName.Contains("email", StringComparison.OrdinalIgnoreCase)
                    || normalizedWorkflowName.Contains("mail", StringComparison.OrdinalIgnoreCase)
                    || normalizedWorkflowName.Contains("draft", StringComparison.OrdinalIgnoreCase)))
            {
                workflowName = "outlook_new_email_draft";
                workflowSteps = BuildOutlookEmailWorkflow();
                return true;
            }
        }

        if (action.ActionType == DesktopActionType.run_app_workflow
            || action.ActionType == DesktopActionType.select_app_command)
        {
            if (appName.Contains("word", StringComparison.OrdinalIgnoreCase)
                && (normalizedWorkflowName.Contains("blank", StringComparison.OrdinalIgnoreCase)
                    || normalizedWorkflowName.Contains("new document", StringComparison.OrdinalIgnoreCase)))
            {
                workflowName = "word_new_document";
                workflowSteps =
                [
                    new ApplicationWorkflowStep
                    {
                        Description = "clicked blank document",
                        SuccessCheck = "word_document_surface_present",
                        UiAction = new UiAction
                        {
                            ActionType = "invoke_element",
                            Locator = new UiElementLocator
                            {
                                AppName = appName,
                                ElementName = "Blank document",
                                AllowPartialNameMatch = true
                            },
                            FallbackKeys = ["^n"]
                        }
                    }
                ];
                return true;
            }

            if (IsBrowser(appName)
                && normalizedWorkflowName.Contains("new tab", StringComparison.OrdinalIgnoreCase))
            {
                workflowName = "browser_new_tab";
                workflowSteps =
                [
                    new ApplicationWorkflowStep
                    {
                        Description = "opened a new browser tab",
                        SuccessCheck = "browser_navigation_ready",
                        UiAction = new UiAction
                        {
                            ActionType = "press_keys",
                            FallbackKeys = ["^t"]
                        }
                    }
                ];
                return true;
            }

            if (appName.Contains("outlook", StringComparison.OrdinalIgnoreCase)
                && (normalizedWorkflowName.Contains("email", StringComparison.OrdinalIgnoreCase)
                    || normalizedWorkflowName.Contains("mail", StringComparison.OrdinalIgnoreCase)
                    || normalizedWorkflowName.Contains("draft", StringComparison.OrdinalIgnoreCase)))
            {
                workflowName = "outlook_new_email_draft";
                workflowSteps = BuildOutlookEmailWorkflow();
                return true;
            }

            if (appName.Contains("outlook", StringComparison.OrdinalIgnoreCase)
                && (normalizedWorkflowName.Contains("calendar", StringComparison.OrdinalIgnoreCase)
                    || normalizedWorkflowName.Contains("appointment", StringComparison.OrdinalIgnoreCase)
                    || normalizedWorkflowName.Contains("event", StringComparison.OrdinalIgnoreCase)))
            {
                workflowName = "outlook_new_calendar_event";
                workflowSteps = BuildOutlookCalendarWorkflow(action.Text);
                return true;
            }

            if ((appName.Contains("visual studio code", StringComparison.OrdinalIgnoreCase)
                    || appName.Contains("code", StringComparison.OrdinalIgnoreCase))
                && (normalizedWorkflowName.Contains("open file", StringComparison.OrdinalIgnoreCase)
                    || normalizedWorkflowName.Contains("quick open", StringComparison.OrdinalIgnoreCase)
                    || normalizedWorkflowName.Contains("code search", StringComparison.OrdinalIgnoreCase)))
            {
                workflowName = "vscode_quick_open";
                workflowSteps =
                [
                    new ApplicationWorkflowStep
                    {
                        Description = "opened the visual studio code quick open palette",
                        SuccessCheck = "editable_text_surface_present",
                        UiAction = new UiAction
                        {
                            ActionType = "press_keys",
                            FallbackKeys = ["^p"]
                        }
                    }
                ];
                return true;
            }
        }

        workflowName = "";
        workflowSteps = [];
        return false;
    }

    private static string ResolveAppName(DesktopAction action, DesktopObservation observation)
    {
        if (!string.IsNullOrWhiteSpace(action.Target?.AppName))
        {
            return action.Target.AppName!;
        }

        if (!string.IsNullOrWhiteSpace(observation.TaskMemory?.ActiveAppName))
        {
            return observation.TaskMemory.ActiveAppName;
        }

        return observation.ForegroundWindow?.ProcessName ?? "";
    }

    private static bool IsBrowser(string appName)
    {
        return appName.Contains("brave", StringComparison.OrdinalIgnoreCase)
            || appName.Contains("chrome", StringComparison.OrdinalIgnoreCase)
            || appName.Contains("edge", StringComparison.OrdinalIgnoreCase)
            || appName.Contains("firefox", StringComparison.OrdinalIgnoreCase)
            || appName.Contains("browser", StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeWorkflowName(string workflowName)
    {
        return workflowName
            .Replace("_", " ", StringComparison.Ordinal)
            .Replace("-", " ", StringComparison.Ordinal)
            .Trim();
    }

    private static IReadOnlyList<ApplicationWorkflowStep> BuildOutlookEmailWorkflow()
    {
        return
        [
            new ApplicationWorkflowStep
            {
                Description = "switched outlook to the mail section",
                SuccessCheck = "editable_text_surface_present",
                UiAction = new UiAction
                {
                    ActionType = "press_keys",
                    FallbackKeys = ["^1"]
                }
            },
            new ApplicationWorkflowStep
            {
                Description = "opened a new outlook email draft",
                SuccessCheck = "editable_text_surface_present",
                UiAction = new UiAction
                {
                    ActionType = "press_keys",
                    FallbackKeys = ["^+m"]
                }
            }
        ];
    }

    private static IReadOnlyList<ApplicationWorkflowStep> BuildOutlookCalendarWorkflow(string? requestedDateText)
    {
        List<ApplicationWorkflowStep> workflowSteps =
        [
            new ApplicationWorkflowStep
            {
                Description = "switched outlook to the calendar section",
                SuccessCheck = "editable_text_surface_present",
                UiAction = new UiAction
                {
                    ActionType = "press_keys",
                    FallbackKeys = ["^2"]
                }
            },
            new ApplicationWorkflowStep
            {
                Description = "opened a new outlook calendar event draft",
                SuccessCheck = "editable_text_surface_present",
                UiAction = new UiAction
                {
                    ActionType = "press_keys",
                    FallbackKeys = ["^+a"]
                }
            }
        ];

        if (!string.IsNullOrWhiteSpace(requestedDateText))
        {
            string normalizedDateText = requestedDateText.Trim();
            (string? startDateText, string? startTimeText, string? endTimeText) = ParseCalendarDateAndTimeHints(normalizedDateText);

            if (!string.IsNullOrWhiteSpace(startDateText))
            {
                workflowSteps.Add(new ApplicationWorkflowStep
                {
                    Description = $"set the outlook event start date to {startDateText}",
                    SuccessCheck = "editable_text_surface_present",
                    UiAction = new UiAction
                    {
                        ActionType = "set_text_value",
                        Text = startDateText,
                        Locator = new UiElementLocator
                        {
                            ElementName = "Start date",
                            ControlType = "Edit",
                            AllowPartialNameMatch = true
                        }
                    }
                });
            }

            if (!string.IsNullOrWhiteSpace(startTimeText))
            {
                workflowSteps.Add(new ApplicationWorkflowStep
                {
                    Description = $"set the outlook event start time to {startTimeText}",
                    SuccessCheck = "editable_text_surface_present",
                    UiAction = new UiAction
                    {
                        ActionType = "set_text_value",
                        Text = startTimeText,
                        Locator = new UiElementLocator
                        {
                            ElementName = "Start time",
                            ControlType = "Edit",
                            AllowPartialNameMatch = true
                        }
                    }
                });
            }

            if (!string.IsNullOrWhiteSpace(endTimeText))
            {
                workflowSteps.Add(new ApplicationWorkflowStep
                {
                    Description = $"set the outlook event end time to {endTimeText}",
                    SuccessCheck = "editable_text_surface_present",
                    UiAction = new UiAction
                    {
                        ActionType = "set_text_value",
                        Text = endTimeText,
                        Locator = new UiElementLocator
                        {
                            ElementName = "End time",
                            ControlType = "Edit",
                            AllowPartialNameMatch = true
                        }
                    }
                });
            }

            if (string.IsNullOrWhiteSpace(startDateText)
                && string.IsNullOrWhiteSpace(startTimeText)
                && string.IsNullOrWhiteSpace(endTimeText))
            {
                workflowSteps.Add(new ApplicationWorkflowStep
                {
                    Description = $"set the outlook event start date to {normalizedDateText}",
                    SuccessCheck = "editable_text_surface_present",
                    UiAction = new UiAction
                    {
                        ActionType = "set_text_value",
                        Text = normalizedDateText,
                        Locator = new UiElementLocator
                        {
                            ElementName = "Start date",
                            ControlType = "Edit",
                            AllowPartialNameMatch = true
                        }
                    }
                });
            }
        }

        return workflowSteps;
    }

    private static (string? StartDateText, string? StartTimeText, string? EndTimeText) ParseCalendarDateAndTimeHints(string requestedDateText)
    {
        string loweredRequestedDateText = requestedDateText.ToLowerInvariant();
        string? startTimeText = null;
        string? endTimeText = null;

        System.Text.RegularExpressions.Match timeRangeMatch = System.Text.RegularExpressions.Regex.Match(
            loweredRequestedDateText,
            @"from\s+(?<start>\d{1,2}(?::\d{2})?\s*(?:am|pm)?)\s+to\s+(?<end>\d{1,2}(?::\d{2})?\s*(?:am|pm)?)",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        if (timeRangeMatch.Success)
        {
            startTimeText = timeRangeMatch.Groups["start"].Value.Trim();
            endTimeText = timeRangeMatch.Groups["end"].Value.Trim();
        }

        string startDateText = requestedDateText;
        if (timeRangeMatch.Success)
        {
            startDateText = requestedDateText.Remove(timeRangeMatch.Index, timeRangeMatch.Length).Trim(' ', ',', ';', '-', '.');
        }

        if (string.IsNullOrWhiteSpace(startDateText))
        {
            startDateText = null!;
        }

        return (startDateText, startTimeText, endTimeText);
    }
}
