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
                workflowSteps = BuildVsCodeQuickOpenWorkflow(action.Text);
                return true;
            }

            if (appName.Contains("outlook", StringComparison.OrdinalIgnoreCase)
                && (normalizedWorkflowName.Contains("fill email", StringComparison.OrdinalIgnoreCase)
                    || normalizedWorkflowName.Contains("fill fields", StringComparison.OrdinalIgnoreCase)
                    || normalizedWorkflowName.Contains("fill mail", StringComparison.OrdinalIgnoreCase)))
            {
                workflowName = "outlook_fill_email_fields";
                workflowSteps = BuildOutlookFillEmailFieldsWorkflow(action.Text);
                return true;
            }

            if (appName.Contains("outlook", StringComparison.OrdinalIgnoreCase)
                && normalizedWorkflowName.Contains("fill calendar", StringComparison.OrdinalIgnoreCase))
            {
                workflowName = "outlook_fill_calendar_fields";
                workflowSteps = BuildOutlookFillCalendarFieldsWorkflow(action.Text);
                return true;
            }

            if ((appName.Contains("whatsapp", StringComparison.OrdinalIgnoreCase))
                && (normalizedWorkflowName.Contains("open chat", StringComparison.OrdinalIgnoreCase)
                    || normalizedWorkflowName.Contains("chat with", StringComparison.OrdinalIgnoreCase)
                    || normalizedWorkflowName.Contains("message", StringComparison.OrdinalIgnoreCase)))
            {
                workflowName = "whatsapp_open_chat";
                workflowSteps = BuildWhatsAppOpenChatWorkflow(action.Text ?? action.Query ?? "");
                return true;
            }

            if (normalizedWorkflowName.Contains("save file as", StringComparison.OrdinalIgnoreCase)
                || normalizedWorkflowName.Contains("save as", StringComparison.OrdinalIgnoreCase))
            {
                workflowName = "save_file_as";
                workflowSteps = BuildSaveFileAsWorkflow(action.Text);
                return true;
            }

            if (normalizedWorkflowName.Contains("save file", StringComparison.OrdinalIgnoreCase)
                || normalizedWorkflowName.Contains("save document", StringComparison.OrdinalIgnoreCase))
            {
                workflowName = "save_file";
                workflowSteps = BuildSaveFileWorkflow(action.Text);
                return true;
            }

            if (normalizedWorkflowName.Contains("close file", StringComparison.OrdinalIgnoreCase)
                || normalizedWorkflowName.Contains("close document", StringComparison.OrdinalIgnoreCase)
                || normalizedWorkflowName.Contains("close tab", StringComparison.OrdinalIgnoreCase))
            {
                workflowName = "close_file";
                workflowSteps =
                [
                    new ApplicationWorkflowStep
                    {
                        Description = "closed the current file or tab",
                        UiAction = new UiAction
                        {
                            ActionType = "press_keys",
                            FallbackKeys = ["^w"]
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

    private static IReadOnlyList<ApplicationWorkflowStep> BuildVsCodeQuickOpenWorkflow(string? fileNameHint)
    {
        List<ApplicationWorkflowStep> steps =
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

        if (!string.IsNullOrWhiteSpace(fileNameHint))
        {
            steps.Add(new ApplicationWorkflowStep
            {
                Description = $"typed file name '{fileNameHint}' into quick open",
                SuccessCheck = "editable_text_surface_present",
                UiAction = new UiAction
                {
                    ActionType = "set_text_value",
                    Text = fileNameHint,
                    Locator = new UiElementLocator
                    {
                        ControlType = "Edit",
                        AllowPartialNameMatch = true
                    }
                }
            });

            steps.Add(new ApplicationWorkflowStep
            {
                Description = "confirmed the file selection",
                SuccessCheck = "editable_text_surface_present",
                UiAction = new UiAction
                {
                    ActionType = "press_keys",
                    FallbackKeys = ["{ENTER}"]
                }
            });
        }

        return steps;
    }

    private static IReadOnlyList<ApplicationWorkflowStep> BuildOutlookFillEmailFieldsWorkflow(string? fieldData)
    {
        List<ApplicationWorkflowStep> steps = [];

        if (string.IsNullOrWhiteSpace(fieldData))
        {
            return steps;
        }

        string[] parts = fieldData.Split('|');
        string to = parts.Length > 0 ? parts[0].Trim() : "";
        string subject = parts.Length > 1 ? parts[1].Trim() : "";
        string body = parts.Length > 2 ? parts[2].Trim() : "";

        if (!string.IsNullOrWhiteSpace(to))
        {
            steps.Add(new ApplicationWorkflowStep
            {
                Description = $"set the To field to {to}",
                SuccessCheck = "editable_text_surface_present",
                UiAction = new UiAction
                {
                    ActionType = "set_text_value",
                    Text = to,
                    Locator = new UiElementLocator
                    {
                        ElementName = "To",
                        ControlType = "Edit",
                        AllowPartialNameMatch = true
                    }
                }
            });
        }

        if (!string.IsNullOrWhiteSpace(subject))
        {
            steps.Add(new ApplicationWorkflowStep
            {
                Description = $"set the Subject field to {subject}",
                SuccessCheck = "editable_text_surface_present",
                UiAction = new UiAction
                {
                    ActionType = "set_text_value",
                    Text = subject,
                    Locator = new UiElementLocator
                    {
                        ElementName = "Subject",
                        ControlType = "Edit",
                        AllowPartialNameMatch = true
                    }
                }
            });
        }

        if (!string.IsNullOrWhiteSpace(body))
        {
            steps.Add(new ApplicationWorkflowStep
            {
                Description = "clicked the message body",
                SuccessCheck = "editable_text_surface_present",
                UiAction = new UiAction
                {
                    ActionType = "focus_element",
                    Locator = new UiElementLocator
                    {
                        ControlType = "Document",
                        AllowPartialNameMatch = true
                    }
                }
            });

            steps.Add(new ApplicationWorkflowStep
            {
                Description = $"typed the email body",
                SuccessCheck = "editable_text_surface_present",
                UiAction = new UiAction
                {
                    ActionType = "set_text_value",
                    Text = body,
                    Locator = new UiElementLocator
                    {
                        ControlType = "Document",
                        AllowPartialNameMatch = true
                    }
                }
            });
        }

        return steps;
    }

    private static IReadOnlyList<ApplicationWorkflowStep> BuildOutlookFillCalendarFieldsWorkflow(string? fieldData)
    {
        List<ApplicationWorkflowStep> steps = [];

        if (string.IsNullOrWhiteSpace(fieldData))
        {
            return steps;
        }

        string[] parts = fieldData.Split('|');
        string title = parts.Length > 0 ? parts[0].Trim() : "";
        string startDate = parts.Length > 1 ? parts[1].Trim() : "";
        string startTime = parts.Length > 2 ? parts[2].Trim() : "";
        string endTime = parts.Length > 3 ? parts[3].Trim() : "";

        if (!string.IsNullOrWhiteSpace(title))
        {
            steps.Add(new ApplicationWorkflowStep
            {
                Description = $"set the event subject to {title}",
                SuccessCheck = "editable_text_surface_present",
                UiAction = new UiAction
                {
                    ActionType = "set_text_value",
                    Text = title,
                    Locator = new UiElementLocator
                    {
                        ElementName = "Subject",
                        ControlType = "Edit",
                        AllowPartialNameMatch = true
                    }
                }
            });
        }

        if (!string.IsNullOrWhiteSpace(startDate))
        {
            steps.Add(new ApplicationWorkflowStep
            {
                Description = $"set the start date to {startDate}",
                SuccessCheck = "editable_text_surface_present",
                UiAction = new UiAction
                {
                    ActionType = "set_text_value",
                    Text = startDate,
                    Locator = new UiElementLocator
                    {
                        ElementName = "Start date",
                        ControlType = "Edit",
                        AllowPartialNameMatch = true
                    }
                }
            });
        }

        if (!string.IsNullOrWhiteSpace(startTime))
        {
            steps.Add(new ApplicationWorkflowStep
            {
                Description = $"set the start time to {startTime}",
                SuccessCheck = "editable_text_surface_present",
                UiAction = new UiAction
                {
                    ActionType = "set_text_value",
                    Text = startTime,
                    Locator = new UiElementLocator
                    {
                        ElementName = "Start time",
                        ControlType = "Edit",
                        AllowPartialNameMatch = true
                    }
                }
            });
        }

        if (!string.IsNullOrWhiteSpace(endTime))
        {
            steps.Add(new ApplicationWorkflowStep
            {
                Description = $"set the end time to {endTime}",
                SuccessCheck = "editable_text_surface_present",
                UiAction = new UiAction
                {
                    ActionType = "set_text_value",
                    Text = endTime,
                    Locator = new UiElementLocator
                    {
                        ElementName = "End time",
                        ControlType = "Edit",
                        AllowPartialNameMatch = true
                    }
                }
            });
        }

        return steps;
    }

    private static IReadOnlyList<ApplicationWorkflowStep> BuildWhatsAppOpenChatWorkflow(string contactName)
    {
        List<ApplicationWorkflowStep> steps =
        [
            new ApplicationWorkflowStep
            {
                Description = "opened the whatsapp search box",
                SuccessCheck = "editable_text_surface_present",
                UiAction = new UiAction
                {
                    ActionType = "press_keys",
                    FallbackKeys = ["^f"]
                }
            }
        ];

        if (!string.IsNullOrWhiteSpace(contactName))
        {
            steps.Add(new ApplicationWorkflowStep
            {
                Description = $"searched for contact '{contactName}'",
                SuccessCheck = "editable_text_surface_present",
                UiAction = new UiAction
                {
                    ActionType = "set_text_value",
                    Text = contactName,
                    Locator = new UiElementLocator
                    {
                        ControlType = "Edit",
                        AllowPartialNameMatch = true
                    }
                }
            });

            steps.Add(new ApplicationWorkflowStep
            {
                Description = "selected the first chat result",
                SuccessCheck = "editable_text_surface_present",
                UiAction = new UiAction
                {
                    ActionType = "press_keys",
                    FallbackKeys = ["{ENTER}"]
                }
            });
        }

        return steps;
    }

    private static IReadOnlyList<ApplicationWorkflowStep> BuildSaveFileWorkflow(string? fileNameHint)
    {
        List<ApplicationWorkflowStep> steps =
        [
            new ApplicationWorkflowStep
            {
                Description = "saved the file with Ctrl+S",
                UiAction = new UiAction
                {
                    ActionType = "press_keys",
                    FallbackKeys = ["^s"]
                }
            }
        ];

        if (!string.IsNullOrWhiteSpace(fileNameHint))
        {
            steps.Add(new ApplicationWorkflowStep
            {
                Description = $"filling save dialog with filename '{fileNameHint}'",
                SuccessCheck = "save_as_dialog_handled",
                UiAction = new UiAction
                {
                    ActionType = "fill_save_dialog",
                    Text = fileNameHint
                }
            });
        }

        return steps;
    }

    private static IReadOnlyList<ApplicationWorkflowStep> BuildSaveFileAsWorkflow(string? fileNameHint)
    {
        List<ApplicationWorkflowStep> steps =
        [
            new ApplicationWorkflowStep
            {
                Description = "opened save as dialog",
                UiAction = new UiAction
                {
                    ActionType = "press_keys",
                    FallbackKeys = ["^+s"]
                }
            }
        ];

        string? name = fileNameHint;
        if (string.IsNullOrWhiteSpace(name))
        {
            name = null;
        }

        steps.Add(new ApplicationWorkflowStep
        {
            Description = $"filling save dialog with filename '{name ?? "provided name"}'",
            SuccessCheck = "save_as_dialog_handled",
            UiAction = new UiAction
            {
                ActionType = "fill_save_dialog",
                Text = name ?? ""
            }
        });

        return steps;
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
