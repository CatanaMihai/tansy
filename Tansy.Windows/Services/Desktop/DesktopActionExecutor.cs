using System.IO;
using Tansy.Windows.Contracts;
using Tansy.Windows.Infrastructure;
using Tansy.Windows.Models.Desktop;
using Tansy.Windows.Models.Progress;
using Tansy.Windows.Services.Desktop.Executors;
using Tansy.Windows.Services.Desktop.Interaction;
using Tansy.Windows.Services.Overlay;
using Tansy.Windows.Services.Progress;
using Tansy.Windows.Services.Search;

namespace Tansy.Windows.Services.Desktop;

public sealed class DesktopActionExecutor : IDesktopActionExecutor
{
    private readonly WindowManagementExecutor windowManagement;
    private readonly TextEntryExecutor textEntry;
    private readonly BrowserNavigationExecutor browserNavigation;
    private readonly MediaControlExecutor mediaControl;
    private readonly SystemSettingsExecutor systemSettings;
    private readonly IApplicationInteractionExecutor applicationInteractionExecutor;
    private readonly NoteOverlayService? noteOverlayService;
    private readonly ILightService? lightService;
    private readonly ActionHistory? history;
    private readonly PersonalSearch? search;
    private readonly ITvService? tvService;

    public DesktopActionExecutor(
        IMediaSessionService mediaSessionService,
        ISystemControlService systemControlService,
        IInstalledAppCatalogService installedAppCatalogService,
        IWindowInventoryService windowInventoryService,
        IUiAutomationService uiAutomationService,
        IApplicationWorkflowLibrary applicationWorkflowLibrary,
        NoteOverlayService? noteOverlayService = null,
        ILightService? lightService = null,
        ActionHistory? history = null,
        PersonalSearch? search = null,
        ITvService? tvService = null)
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
        this.lightService = lightService;
        this.history = history;
        this.search = search;
        this.tvService = tvService;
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
        List<string> findings = [];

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
                TansyWindowsLogger.Log($"DesktopActionExecutor: action {action.ActionType} failed: {result.FailureReason}");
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

            history?.Record(action, currentObservation);
            if (result.Findings.Length > 0)
            {
                findings.Add(result.Findings);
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
            Findings = string.Join(Environment.NewLine + Environment.NewLine, findings),
            CompletedActionSummaries = completedActionSummaries
        };
    }

    private async Task<DesktopExecutionResult> ExecuteActionAsync(
        DesktopAction action,
        DesktopObservation observation,
        CancellationToken cancellationToken)
    {
        TansyWindowsLogger.Log($"DesktopActionExecutor: executing {action.ActionType}.");

        return action.ActionType switch
        {
            DesktopActionType.open_app => await windowManagement.OpenAppAsync(action, observation, cancellationToken),
            DesktopActionType.focus_window => windowManagement.FocusApp(action, observation),
            DesktopActionType.move_window_to_display => windowManagement.MoveWindowToDisplay(action, observation),
            DesktopActionType.minimize_window => windowManagement.MinimizeWindow(action, observation),
            DesktopActionType.minimize_all_windows => windowManagement.MinimizeAllWindows(action),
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
            DesktopActionType.write_code => await textEntry.WriteCodeAsync(action, observation, cancellationToken),
            DesktopActionType.press_keys => ExecutePressKeys(action, observation),
            DesktopActionType.set_system_volume => systemSettings.SetSystemVolume(action, observation),
            DesktopActionType.set_light => await ExecuteSetLightAsync(action, cancellationToken),
            DesktopActionType.control_tv => await ExecuteControlTvAsync(action, cancellationToken),
            DesktopActionType.search_my_things => await SearchAsync(action, observation, cancellationToken),
            DesktopActionType.read_file => await ReadFileAsync(action, cancellationToken),
            DesktopActionType.open_file => OpenFile(action),
            DesktopActionType.undo_action => await UndoAsync(action, observation, cancellationToken),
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

    private async Task<DesktopExecutionResult> ExecuteSetLightAsync(DesktopAction action, CancellationToken cancellationToken)
    {
        try
        {
            string outcome = lightService is null
                ? throw new LightException("I can't control lights here.")
                : await lightService.ChangeAsync(action.Light ?? new LightChange(), cancellationToken);
            return new DesktopExecutionResult { WasSuccessful = true, SpokenOutcome = outcome };
        }
        catch (LightException exception)
        {
            return new DesktopExecutionResult
            {
                WasSuccessful = false,
                SpokenOutcome = exception.Message,
                FailedActionType = action.ActionType.ToString(),
                FailureReason = exception.Message,
                VerificationSummary = exception.Message
            };
        }
    }

    private async Task<DesktopExecutionResult> ExecuteControlTvAsync(DesktopAction action, CancellationToken cancellationToken)
    {
        try
        {
            string outcome = tvService is null
                ? throw new TvException("I can't control a TV here.")
                : await tvService.RunAsync(action.Tv ?? new TvCommand(), cancellationToken);
            return new DesktopExecutionResult { WasSuccessful = true, SpokenOutcome = outcome };
        }
        catch (TvException exception)
        {
            return new DesktopExecutionResult
            {
                WasSuccessful = false,
                SpokenOutcome = exception.Message,
                FailedActionType = action.ActionType.ToString(),
                FailureReason = exception.Message,
                VerificationSummary = exception.Message
            };
        }
    }

    // ── Finding and reading the user's things ─────────────────────────

    private async Task<DesktopExecutionResult> SearchAsync(DesktopAction action, DesktopObservation observation, CancellationToken cancellationToken) =>
        search is null || string.IsNullOrWhiteSpace(action.Query)
            ? Fail(action, "there was nothing to search for.")
            : Find(await search.SearchAsync(action.Query, observation, cancellationToken));

    private static async Task<DesktopExecutionResult> ReadFileAsync(DesktopAction action, CancellationToken cancellationToken)
    {
        // A long lecture is about 30,000 characters.
        const int longestText = 60000;
        string filePath = action.Text ?? "";
        if (!File.Exists(filePath))
        {
            return Fail(action, $"there is no file at {filePath}.");
        }

        try
        {
            string text = await DocumentReader.ReadAsync(filePath, longestText, cancellationToken);
            return Find(text.Length == 0
                ? $"{filePath} has no text in it. It may be a scan, so open it and look at it instead."
                : $"The text of {filePath}{(text.Length == longestText ? ", which goes on after this" : "")}:{Environment.NewLine}{text}");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException or TimeoutException or System.Text.Json.JsonException)
        {
            return Fail(action, $"i couldn't read {Path.GetFileName(filePath)}: {exception.Message}");
        }
    }

    private static DesktopExecutionResult OpenFile(DesktopAction action)
    {
        string filePath = action.Text ?? "";
        if (!File.Exists(filePath) && !Directory.Exists(filePath))
        {
            return Fail(action, $"there is no file at {filePath}.");
        }

        // A search result is only a name, so opening one must never run a program.
        if (File.Exists(filePath) && !SafeToOpenExtensions.Contains(Path.GetExtension(filePath)))
        {
            return Fail(action, $"{Path.GetFileName(filePath)} is not a document, so i won't open it.");
        }

        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(filePath) { UseShellExecute = true });
            return new DesktopExecutionResult { WasSuccessful = true, SpokenOutcome = $"opened {Path.GetFileName(filePath)}." };
        }
        catch (Exception exception)
        {
            TansyWindowsLogger.LogException("DesktopActionExecutor.OpenFile", exception);
            return Fail(action, $"windows couldn't open {Path.GetFileName(filePath)}.");
        }
    }

    private static readonly HashSet<string> SafeToOpenExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".docx", ".doc", ".pptx", ".ppt", ".xlsx", ".xls", ".csv", ".txt", ".md", ".html", ".htm", ".rtf", ".ipynb",
        ".png", ".jpg", ".jpeg", ".gif", ".webp", ".mp3", ".m4a", ".wav", ".mp4", ".mkv", ".mov"
    };

    private static DesktopExecutionResult Find(string findings) => new() { WasSuccessful = true, SpokenOutcome = "", Findings = findings };

    private static DesktopExecutionResult Fail(DesktopAction action, string reason) => new()
    {
        WasSuccessful = false,
        SpokenOutcome = reason,
        FailedActionType = action.ActionType.ToString(),
        FailureReason = reason,
        NeedsRepair = true,
        VerificationSummary = reason
    };

    // ── Undoing ───────────────────────────────────────────────────────

    private async Task<DesktopExecutionResult> UndoAsync(DesktopAction action, DesktopObservation observation, CancellationToken cancellationToken)
    {
        PastAction? pastAction = action.HistoryId is int id ? history?.Find(id) : history?.Actions.LastOrDefault(past => past.CanUndo);
        if (pastAction is not { CanUndo: true, UndoAction: { } undoAction })
        {
            return Fail(action, "that can't be undone automatically.");
        }

        // Closing the wrong one of several windows would be worse than not undoing anything.
        if (undoAction.ActionType == DesktopActionType.close_window
            && WindowFinder.FindAll(undoAction.Target?.AppName ?? "", observation.OpenWindows).Count > 1)
        {
            return Fail(action, $"{undoAction.Target?.AppName} has more than one window open now, so i can't tell which one to close.");
        }

        DesktopExecutionResult result = await ExecuteActionAsync(undoAction, observation, cancellationToken);
        if (result.WasSuccessful)
        {
            history!.MarkUndone(pastAction.Id);
        }
        return result.WasSuccessful
            ? new DesktopExecutionResult { WasSuccessful = true, SpokenOutcome = $"undid this: {pastAction.Description}." }
            : result;
    }

    private DesktopExecutionResult ExecuteShowNote(DesktopAction action)
    {
        string title = action.Target?.ElementName ?? "Tansy Note";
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
        TansyWindowsLogger.Log($"DesktopActionExecutor: showed note overlay '{title}'.");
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

        TansyWindowsLogger.Log($"DesktopActionExecutor: browser_read_page captured '{observation.BrowserPage.PageTitle}'.");
        return new DesktopExecutionResult
        {
            WasSuccessful = true,
            SpokenOutcome = $"i read the page '{observation.BrowserPage.PageTitle}'.",
            VerificationSummary = $"browser page snapshot captured: {observation.BrowserPage.PageTitle}"
        };
    }

    private static DesktopExecutionResult ExecutePressKeys(DesktopAction action, DesktopObservation observation)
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

        // Keys go to whichever window is in front. Shortcuts with the Windows key work anywhere.
        if (!KeyboardInput.UsesWindowsKey(action.Keys)
            && FindWindowForKeys(action, observation) is { } window
            && !WindowActivator.BringToFront(window.Handle))
        {
            return FailToPressKeys(action, $"windows didn't let me bring '{window.Title}' to the front, so i pressed nothing.");
        }

        if (!KeyboardInput.TryPress(action.Keys))
        {
            return FailToPressKeys(action, $"i couldn't press {string.Join(" + ", action.Keys)}.");
        }

        TansyWindowsLogger.Log($"DesktopActionExecutor: pressed keys {string.Join(", ", action.Keys)}.");
        return new DesktopExecutionResult
        {
            WasSuccessful = true,
            SpokenOutcome = "",
            VerificationSummary = "keyboard shortcut sent."
        };
    }

    // After a typed request, Tansy's own window is in front, but the keys are for the one behind it.
    private static WindowInfo? FindWindowForKeys(DesktopAction action, DesktopObservation observation) =>
        action.Target is null
            ? observation.ForegroundWindow?.ProcessId == Environment.ProcessId ? observation.Reading?.Window : null
            : WindowFinder.Find(action.Target, observation);

    private static DesktopExecutionResult FailToPressKeys(DesktopAction action, string reason) => new()
    {
        WasSuccessful = false,
        SpokenOutcome = reason,
        FailedActionType = action.ActionType.ToString(),
        FailureReason = reason,
        NeedsRepair = true,
        VerificationSummary = "no keys were pressed."
    };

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
