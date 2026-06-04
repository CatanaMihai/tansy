using Clicky.Windows.Contracts;
using Clicky.Windows.Infrastructure;
using Clicky.Windows.Models.Desktop;
using Clicky.Windows.Services.Desktop.Executors;
using Clicky.Windows.Services.Desktop.Interaction;
using Clicky.Windows.Services.Overlay;

namespace Clicky.Windows.Services.Desktop;

public sealed class DesktopActionExecutor : IDesktopActionExecutor
{
    private readonly WindowManagementExecutor windowManagement;
    private readonly TextEntryExecutor textEntry;
    private readonly BrowserNavigationExecutor browserNavigation;
    private readonly MediaControlExecutor mediaControl;
    private readonly SystemSettingsExecutor systemSettings;
    private readonly IApplicationInteractionExecutor applicationInteractionExecutor;
    private readonly NoteOverlayService? noteOverlayService;

    public DesktopActionExecutor(
        IMediaSessionService mediaSessionService,
        ISystemControlService systemControlService,
        IInstalledAppCatalogService installedAppCatalogService,
        IWindowInventoryService windowInventoryService,
        IUiAutomationService uiAutomationService,
        IApplicationWorkflowLibrary applicationWorkflowLibrary,
        NoteOverlayService? noteOverlayService = null)
    {
        windowManagement = new WindowManagementExecutor(installedAppCatalogService);
        textEntry = new TextEntryExecutor();
        browserNavigation = new BrowserNavigationExecutor(windowInventoryService);
        mediaControl = new MediaControlExecutor(mediaSessionService, installedAppCatalogService);
        systemSettings = new SystemSettingsExecutor(systemControlService);
        applicationInteractionExecutor = new ApplicationInteractionExecutor(
            uiAutomationService,
            applicationWorkflowLibrary,
            windowInventoryService,
            textEntry);
        this.noteOverlayService = noteOverlayService;
    }

    public async Task<DesktopExecutionResult> ExecutePlanAsync(
        DesktopActionPlan plan,
        DesktopObservation currentObservation,
        CancellationToken cancellationToken)
    {
        if (plan.Actions.Count == 0)
        {
            return new DesktopExecutionResult
            {
                WasSuccessful = true,
                SpokenOutcome = "",
                VerificationSummary = "no action execution was needed.",
                CompletedActionSummaries = []
            };
        }

        List<string> outcomes = [];
        List<string> completedActionSummaries = [];

        foreach (DesktopAction action in plan.Actions)
        {
            cancellationToken.ThrowIfCancellationRequested();

            DesktopExecutionResult result = await ExecuteActionAsync(action, currentObservation, cancellationToken);
            if (!string.IsNullOrWhiteSpace(result.SpokenOutcome))
            {
                outcomes.Add(result.SpokenOutcome);
            }
            if (result.CompletedActionSummaries.Count > 0)
            {
                completedActionSummaries.AddRange(result.CompletedActionSummaries);
            }
            else if (!string.IsNullOrWhiteSpace(result.SpokenOutcome))
            {
                completedActionSummaries.Add(result.SpokenOutcome);
            }

            if (!result.WasSuccessful)
            {
                ClickyWindowsLogger.Log($"DesktopActionExecutor: action {action.ActionType} failed: {result.FailureReason}");
                return new DesktopExecutionResult
                {
                    WasSuccessful = false,
                    SpokenOutcome = result.SpokenOutcome,
                    FailedActionType = result.FailedActionType,
                    FailureReason = result.FailureReason,
                    NeedsRepair = result.NeedsRepair,
                    VerificationSummary = result.VerificationSummary,
                    CompletedActionSummaries = completedActionSummaries,
                    CurrentTargetApp = result.CurrentTargetApp,
                    CurrentWorkflowName = result.CurrentWorkflowName,
                    CurrentUiTarget = result.CurrentUiTarget
                };
            }

            if (RequiresDelayAfter(action))
            {
                await Task.Delay(500, cancellationToken);
            }
        }

        string combinedOutcome = outcomes.Count > 0 ? string.Join(" ", outcomes) : "done.";
        return new DesktopExecutionResult
        {
            WasSuccessful = true,
            SpokenOutcome = combinedOutcome,
            VerificationSummary = plan.SuccessChecks.Count > 0
                ? $"expected checks: {string.Join("; ", plan.SuccessChecks)}"
                : "desktop actions executed.",
            CompletedActionSummaries = completedActionSummaries
        };
    }

    private async Task<DesktopExecutionResult> ExecuteActionAsync(
        DesktopAction action,
        DesktopObservation observation,
        CancellationToken cancellationToken)
    {
        ClickyWindowsLogger.Log($"DesktopActionExecutor: executing {action.ActionType}.");

        return action.ActionType switch
        {
            DesktopActionType.open_app => await windowManagement.OpenAppAsync(action, observation, cancellationToken),
            DesktopActionType.focus_window => windowManagement.FocusApp(action, observation),
            DesktopActionType.move_window_to_display => windowManagement.MoveWindowToDisplay(action, observation),
            DesktopActionType.minimize_window => windowManagement.MinimizeWindow(action, observation),
            DesktopActionType.restore_window => windowManagement.RestoreWindow(action, observation),
            DesktopActionType.maximize_window => windowManagement.MaximizeWindow(action, observation),
            DesktopActionType.close_window => windowManagement.CloseWindow(action, observation),
            DesktopActionType.open_url => browserNavigation.OpenUrl(action, observation),
            DesktopActionType.browser_search => browserNavigation.BrowserSearch(action, observation),
            DesktopActionType.browser_open_youtube_video => await browserNavigation.OpenYouTubeVideoAsync(action, observation, cancellationToken),
            DesktopActionType.switch_browser_tab => browserNavigation.SwitchBrowserTab(action, observation),
            DesktopActionType.click_visible_target => await ExecuteVisibleTarget(action, observation, cancellationToken),
            DesktopActionType.scroll_surface => browserNavigation.ScrollSurface(action, observation),
            DesktopActionType.type_text => await textEntry.TypeTextAsync(action, observation, cancellationToken),
            DesktopActionType.press_keys => ExecutePressKeys(action),
            DesktopActionType.set_system_volume => systemSettings.SetSystemVolume(action, observation),
            DesktopActionType.media_play_pause => await mediaControl.PlayPauseAsync(action, observation, cancellationToken),
            DesktopActionType.media_next => await mediaControl.NextTrackAsync(action, observation, cancellationToken),
            DesktopActionType.media_previous => await mediaControl.PreviousTrackAsync(action, observation, cancellationToken),
            DesktopActionType.play_media_query => await mediaControl.PlayMediaQueryAsync(action, observation, cancellationToken),
            DesktopActionType.interact_with_app => await applicationInteractionExecutor.ExecuteAsync(action, observation, cancellationToken),
            DesktopActionType.open_new_document => await applicationInteractionExecutor.ExecuteAsync(action, observation, cancellationToken),
            DesktopActionType.click_ui_element => await applicationInteractionExecutor.ExecuteAsync(action, observation, cancellationToken),
            DesktopActionType.set_focused_text => await applicationInteractionExecutor.ExecuteAsync(action, observation, cancellationToken),
            DesktopActionType.select_app_command => await applicationInteractionExecutor.ExecuteAsync(action, observation, cancellationToken),
            DesktopActionType.run_app_workflow => await applicationInteractionExecutor.ExecuteAsync(action, observation, cancellationToken),
            DesktopActionType.show_note => ExecuteShowNote(action),
            DesktopActionType.browser_read_page => ExecuteBrowserReadPage(action, observation),
            _ => new DesktopExecutionResult
            {
                WasSuccessful = false,
                SpokenOutcome = $"i don't know how to perform '{action.ActionType}'.",
                FailedActionType = action.ActionType.ToString(),
                FailureReason = "unknown action type"
            }
        };
    }

    private DesktopExecutionResult ExecuteShowNote(DesktopAction action)
    {
        string title = action.Target?.ElementName ?? "Clicky Note";
        string content = action.Text ?? "";

        if (string.IsNullOrWhiteSpace(content))
        {
            return new DesktopExecutionResult
            {
                WasSuccessful = false,
                SpokenOutcome = "i had no content to show in a note.",
                FailedActionType = action.ActionType.ToString(),
                FailureReason = "no note content"
            };
        }

        noteOverlayService?.ShowNote(title, content);
        ClickyWindowsLogger.Log($"DesktopActionExecutor: showed note overlay '{title}'.");
        return new DesktopExecutionResult
        {
            WasSuccessful = true,
            SpokenOutcome = "i've placed the notes on your screen.",
            VerificationSummary = "note overlay shown."
        };
    }

    private static DesktopExecutionResult ExecuteBrowserReadPage(DesktopAction action, DesktopObservation observation)
    {
        if (observation.BrowserPage is null)
        {
            return new DesktopExecutionResult
            {
                WasSuccessful = false,
                SpokenOutcome = "i couldn't read the browser page — make sure a browser is in the foreground.",
                FailedActionType = action.ActionType.ToString(),
                FailureReason = "no browser page snapshot available"
            };
        }

        ClickyWindowsLogger.Log($"DesktopActionExecutor: browser_read_page captured '{observation.BrowserPage.PageTitle}'.");
        return new DesktopExecutionResult
        {
            WasSuccessful = true,
            SpokenOutcome = $"i read the page '{observation.BrowserPage.PageTitle}'.",
            VerificationSummary = $"browser page snapshot captured: {observation.BrowserPage.PageTitle}"
        };
    }

    private static DesktopExecutionResult ExecutePressKeys(DesktopAction action)
    {
        if (action.Keys is null || action.Keys.Length == 0)
        {
            return new DesktopExecutionResult
            {
                WasSuccessful = false,
                SpokenOutcome = "no keys were specified.",
                FailedActionType = action.ActionType.ToString(),
                FailureReason = "no keys specified",
                VerificationSummary = "key execution request was incomplete."
            };
        }

        try
        {
            System.Windows.Forms.SendKeys.SendWait(string.Concat(action.Keys.Select(ConvertKeyToSendKeysToken)));
            ClickyWindowsLogger.Log($"DesktopActionExecutor: pressed keys {string.Join(", ", action.Keys)}.");
            return new DesktopExecutionResult
            {
                WasSuccessful = true,
                SpokenOutcome = "",
                VerificationSummary = "keyboard shortcut sent."
            };
        }
        catch (Exception ex)
        {
            ClickyWindowsLogger.LogException("DesktopActionExecutor.ExecutePressKeys", ex);
            return new DesktopExecutionResult
            {
                WasSuccessful = false,
                SpokenOutcome = "i couldn't send the key combination.",
                FailedActionType = action.ActionType.ToString(),
                FailureReason = ex.Message,
                VerificationSummary = "keyboard shortcut failed."
            };
        }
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

    private static bool RequiresDelayAfter(DesktopAction action)
    {
        return action.ActionType is
            DesktopActionType.open_app or
            DesktopActionType.open_url or
            DesktopActionType.browser_open_youtube_video or
            DesktopActionType.play_media_query;
    }

    private async Task<DesktopExecutionResult> ExecuteVisibleTarget(
        DesktopAction action,
        DesktopObservation observation,
        CancellationToken cancellationToken)
    {
        if (IsBrowserLikeActionTarget(action, observation))
        {
            return browserNavigation.ClickVisibleTarget(action, observation);
        }

        return await applicationInteractionExecutor.ExecuteAsync(action, observation, cancellationToken);
    }

    private static bool IsBrowserLikeActionTarget(DesktopAction action, DesktopObservation observation)
    {
        string candidate = action.Target?.AppName
            ?? action.Target?.WindowTitle
            ?? observation.ForegroundWindow?.ProcessName
            ?? observation.ForegroundWindow?.Title
            ?? "";

        string loweredCandidate = candidate.ToLowerInvariant();
        return loweredCandidate.Contains("chrome", StringComparison.Ordinal)
            || loweredCandidate.Contains("edge", StringComparison.Ordinal)
            || loweredCandidate.Contains("brave", StringComparison.Ordinal)
            || loweredCandidate.Contains("firefox", StringComparison.Ordinal)
            || loweredCandidate.Contains("opera", StringComparison.Ordinal)
            || loweredCandidate.Contains("vivaldi", StringComparison.Ordinal)
            || loweredCandidate.Contains("browser", StringComparison.Ordinal);
    }
}
