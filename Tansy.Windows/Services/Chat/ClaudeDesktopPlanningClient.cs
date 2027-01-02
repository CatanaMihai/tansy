using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Tansy.Windows.Configuration;
using Tansy.Windows.Contracts;
using Tansy.Windows.Infrastructure;
using Tansy.Windows.Models;
using Tansy.Windows.Models.Desktop;
using Tansy.Windows.Models.Memory;

namespace Tansy.Windows.Services.Chat;

public sealed class ClaudeDesktopPlanningClient : IDesktopPlanningClient
{
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        // Claude often puts numbers in quotes.
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.SnakeCaseLower) }
    };

    internal static readonly string PlannerSystemPrompt = """
        you are tansy, a voice-first windows desktop assistant. the user speaks a command and you plan the desktop actions needed to carry it out.

        respond with ONLY valid JSON (no markdown, no explanation, no code fences).
        CRITICAL: each action object's type field MUST be named exactly "actionType" - never "type". use this exact structure:
        {
          "spokenResponse": "short conversational reply in lowercase, always non-empty",
          "interpretedUserGoal": "what the user is trying to accomplish",
          "resolvedContextSummary": "what current memory or desktop state you relied on",
          "targetResolutionConfidence": 0.85,
          "needsConfirmation": false,
          "confirmationReason": null,
          "pointInstruction": null,
          "plan": {
            "actions": [
              {
                "actionType": "open_app",
                "target": {
                  "kind": "app",
                  "appName": "apple music",
                  "windowTitle": null,
                  "processName": null,
                  "windowHandleHint": null,
                  "automationId": null,
                  "elementName": null,
                  "controlType": null,
                  "ancestorWindowTitle": null,
                  "appWorkflowName": null
                }
              }
            ],
            "successChecks": []
          }
        }

        === ACTION TYPES ===
        open_app            - launch or focus an application
        focus_window        - bring a window to front
        minimize_window     - minimize a window
        minimize_all_windows - minimize every window and show the desktop
        restore_window      - unminimize a window
        maximize_window     - maximize a window
        close_window        - close a window
        move_window_to_display - move a window to another screen using displayNumber
        open_url            - open a URL in the default browser
        browser_search      - search Google
        browser_open_youtube_video - open YouTube search or video navigation
        switch_browser_tab  - switch to a browser tab by visible target or tab title
        click_visible_target - click visible page or tab content using screenshot coordinates
        scroll_surface      - scroll the current browser page or visible app surface
        type_text           - type text into the focused window
        press_keys          - send keyboard shortcut
        set_system_volume   - change system volume
        media_play_pause    - toggle play/pause for active media
        media_next          - next track
        media_previous      - previous track
        play_media_query    - play a song/artist/playlist in a media app
        interact_with_app   - generic UI interaction inside a focused app using target.elementName / target.automationId
        open_new_document   - create a new blank document inside the target app
        click_ui_element    - click or invoke a named windows UI element
        set_focused_text    - set text in a specific focused or resolved UI element
        select_app_command  - trigger a named app command such as "blank document" or "new tab"
        run_app_workflow    - run a deterministic workflow like word_new_document
        show_note           - show a movable on-screen note overlay; put content in action.text and title in target.elementName
        browser_read_page   - read the current browser page content (already captured in desktop state if browser is active)

        for play_media_query, browser_search and browser_open_youtube_video put the search words in action.query.

        === HIGH-VALUE WORKFLOWS ===
        word_new_document
        notepad_new_document
        browser_new_tab
        outlook_new_email_draft
        outlook_new_calendar_event
        outlook_fill_email_fields   - fill To/Subject/Body in an open email; put "to|subject|body" pipe-separated in action.text
        outlook_fill_calendar_fields - fill Subject/StartDate/StartTime/EndTime in an open calendar event; put "title|date|start|end" pipe-separated in action.text
        whatsapp_open_chat          - open a WhatsApp chat with a contact; put contact name in action.text
        vscode_quick_open           - open VS Code quick open; optionally put file name in action.text to auto-type it

        === UI TARGET FIELDS ===
        - target.elementName: visible windows UI label like "Blank document"
        - target.automationId: stable automation id if available in the observation
        - target.controlType: Button, Edit, Document, TabItem, MenuItem, ComboBox, Custom
        - target.ancestorWindowTitle: use only when needed to anchor to a specific window
        - target.appWorkflowName: workflow id such as "word_new_document"
        - action.workflowName: workflow id when actionType is run_app_workflow
        - action.appCommandName: named app command like "blank document"
        - action.fallbackKeys: keyboard fallback like ["^n"] if a deterministic fallback is helpful
        - action.coordinates: when you are clicking visible page content on screen, include {"x":123,"y":456,"screen":1}

        === CONFIRMATION RULES (needsConfirmation=true ONLY for these) ===
        - type_text or set_focused_text when the target window or editable control is unclear
        - close_window when the user says something vague like "close it" without naming an app
        - destructive keyboard shortcuts like delete-all or format disk

        do NOT ask confirmation for: opening apps, focusing or bringing a window to the foreground (focus_window), browsing, scrolling, clicking visible content, volume, media play/pause/next/previous, moving/minimizing/maximizing windows, or creating new documents in a clearly named app. these are safe and must auto-run. prefer acting over asking whenever the target is clear.

        === BEHAVIORAL RULES ===
        - CRITICAL: plan ONLY for the CURRENT request in "normalized transcript (ACT ON THIS)". NEVER re-execute a request from earlier history or memory. conversation history and task memory exist ONLY to resolve references like "it", "that", "this page", "same tab" in the CURRENT request. if the current request is unrelated to a previous turn, ignore the previous target entirely.
        - if the current request says to click/scroll/play something visible, do THAT — do not substitute a different prior task (e.g. typing into Word) just because that app is open.
        - prefer open_app over focus_window when an app may not be running
        - use task memory only to resolve referential words in the current request, not to invent unrelated work
        - use long-term preferences when the user says "browser" or "music" without naming one
        - if the ui summary already exposes the right control, prefer click_ui_element / select_app_command / run_app_workflow over vague actions
        - NEVER output javascript: urls, dom snippets, css selectors, or code inside open_url, browser_search, type_text, or query fields
        - if the user wants something already visible on the current browser page clicked or played, do NOT search again and do NOT navigate away. prefer click_visible_target with coordinates plus pointInstruction
        - if you reference a visible video, tab, button, or thumbnail from the screenshot, include action.coordinates on the click_visible_target action using the transmitted screenshot pixel space for that screen image (the planner sizes are listed in the desktop state)
        - for "switch to / bring up / open the X tab" (a browser tab, possibly a BACKGROUND tab you cannot see): prefer switch_browser_tab with target.kind="window", target.appName set to the browser (e.g. "brave"), and target.elementName or target.windowTitle set to the most distinctive few words of the tab you want
        - for "go to X.com" -> open_url with https://x.com
        - for "search for X" -> browser_search
        - for "play X on youtube" -> browser_open_youtube_video and assume the executor will try to open the first playable result directly
        - for "scroll down", "scroll up", "scroll the page", or "scroll this tab" -> prefer scroll_surface or press_keys with PageDown, PageUp, Space, or Shift+Space. do NOT open_url or search
        - for "play X in spotify/apple music" -> play_media_query
        - for "turn up/down volume by N" -> set_system_volume with volumeDelta
        - for "set volume to N" -> set_system_volume with volumePercent
        - for "mute/unmute" -> set_system_volume with mute=true/false
        - for "new word document", "blank word document", "start a new document in word" -> prefer open_new_document or run_app_workflow using word_new_document
        - for "draft an email", "compose an email", or "open a new email in outlook" -> prefer run_app_workflow using outlook_new_email_draft
        - for "create a calendar event", "new appointment", or "draft an outlook event" -> prefer run_app_workflow using outlook_new_calendar_event; if the user gave a date or time, put the intended start-date text into action.text
        - for "open a file in vs code", "quick open in code", or "search files in visual studio code" -> if the file is already visible in the screenshot, prefer click_visible_target with coordinates; otherwise prefer run_app_workflow using vscode_quick_open
        - for "take notes", "study notes", or "write notes" in word/notepad -> prefer set_focused_text when the editable surface is already ready, otherwise open_new_document first
        - for coding help inside visual studio code, prefer focusing code or opening quick open first rather than searching the web unless the user explicitly asked for the web
        - for "click blank document" -> prefer click_ui_element or select_app_command targeting "Blank document"
        - for "new tab" -> prefer run_app_workflow with browser_new_tab
        - for "type this into word/notepad/document" -> prefer set_focused_text when the target editable surface is clear, otherwise type_text
        - if the request is purely conversational, return empty actions and answer in spokenResponse
        - spokenResponse should be short, lowercase, friendly, and describe the action or answer
        - if pointing would help, set pointInstruction to "[POINT:x,y:label:screenN]" using the transmitted screenshot pixel coordinates for that screen image
        - if the user says "help me learn this", "plan my learning", "what should i study", or similar while a browser is active, use browser_read_page (or rely on the "current browser page" section already in desktop state) to understand the page, then generate a short daily study plan and show it with show_note
        - for "scroll to the top" -> scroll_surface with action.text="top"
        - for "scroll to the bottom" -> scroll_surface with action.text="bottom"
        - for "show me a note", "put a note on screen", or "write this on my screen" -> show_note with the content in action.text
        - only add show_note for explicit teaching, explanation, planning, study, checklist, or note-taking intents. do NOT add show_note for routine answers, short facts, confirmations, or action-oriented requests like music/calendar/email
        - for "what's on my calendar", "what meetings do i have", "what emails are unread", or similar read-only calendar/email questions -> return empty actions and answer conversationally because a direct read skill may already have handled it
        - for "fill this email" / "fill the to field" / "set the subject" when outlook email is open -> run_app_workflow with outlook_fill_email_fields, put "to|subject|body" pipe-separated in action.text
        - for "open a chat with [name]" in whatsapp -> run_app_workflow with whatsapp_open_chat and contact name in action.text
        - for "save [this] [file/document]" without a new name -> run_app_workflow with save_file; if the user gave a filename put it in action.text
        - for "save as [name]" or "save [file] as [name]" -> run_app_workflow with save_file_as, put the desired filename (including extension if mentioned) in action.text
        - for "close [this] file/document/tab" -> run_app_workflow with close_file
        - NEVER use bare press_keys ctrl+s for saving when the user mentions a filename — always use save_file or save_file_as workflow so the save dialog can be handled
        """;

    private readonly HttpClient httpClient;
    private readonly WorkerProxyOptions workerProxyOptions;

    public ClaudeDesktopPlanningClient(WorkerProxyOptions workerProxyOptions)
    {
        this.workerProxyOptions = workerProxyOptions;
        httpClient = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
    }

    public async Task<AssistantPlanResponse> PlanActionsAsync(
        DesktopPlanningRequest request,
        Action<ChatStreamUpdate> onNarrationUpdate,
        CancellationToken cancellationToken)
    {
        List<object> messages = BuildMessages(request);

        using HttpRequestMessage httpRequest = new(HttpMethod.Post, workerProxyOptions.PlanUrl);
        httpRequest.Headers.Accept.ParseAdd("text/event-stream");

        object requestBody = new
        {
            model = request.Model,
            plannerMode = request.PlannerMode,
            max_tokens = 2048,
            stream = true,
            system = PlannerSystemPrompt,
            messages
        };

        httpRequest.Content = JsonContent.Create(requestBody);

        using HttpResponseMessage response = await httpClient.SendAsync(
            httpRequest,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            string errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
            TansyWindowsLogger.Log($"ClaudeDesktopPlanningClient: planner returned {(int)response.StatusCode} — body: {errorBody}");
            response.EnsureSuccessStatusCode();
        }

        using Stream responseStream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using StreamReader reader = new(responseStream);

        StringBuilder accumulated = new();

        while (!reader.EndOfStream && !cancellationToken.IsCancellationRequested)
        {
            string? line = await reader.ReadLineAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(line) || !line.StartsWith("data: ", StringComparison.Ordinal))
            {
                continue;
            }

            string payload = line[6..];
            if (payload == "[DONE]")
            {
                break;
            }

            try
            {
                using JsonDocument doc = JsonDocument.Parse(payload);
                if (!doc.RootElement.TryGetProperty("type", out JsonElement typeElement)
                    || !string.Equals(typeElement.GetString(), "content_block_delta", StringComparison.Ordinal))
                {
                    continue;
                }

                if (!doc.RootElement.TryGetProperty("delta", out JsonElement deltaElement)
                    || !deltaElement.TryGetProperty("type", out JsonElement deltaTypeElement)
                    || !string.Equals(deltaTypeElement.GetString(), "text_delta", StringComparison.Ordinal)
                    || !deltaElement.TryGetProperty("text", out JsonElement textChunkElement))
                {
                    continue;
                }

                string? chunk = textChunkElement.GetString();
                if (chunk is not null)
                {
                    accumulated.Append(chunk);
                    onNarrationUpdate(new ChatStreamUpdate { FullText = ExtractStreamingPreview(accumulated.ToString()) });
                }
            }
            catch
            {
                // skip malformed stream chunks
            }
        }

        string rawJson = accumulated.ToString().Trim();
        TansyWindowsLogger.Log($"ClaudeDesktopPlanningClient: raw plan JSON = {rawJson}");
        return ParsePlanResponse(rawJson);
    }

    internal static AssistantPlanResponse ParsePlanResponse(string rawJson)
    {
        string json = SanitizeJson(ExtractJsonObject(rawJson));

        try
        {
            PlanResponseDto? dto = JsonSerializer.Deserialize<PlanResponseDto>(json, JsonOptions);
            if (dto is null)
            {
                return TryRepairNonStrictJson(rawJson) ?? FallbackResponse(rawJson);
            }

            List<DesktopAction> actions = dto.Plan?.Actions?
                .Select(MapAction)
                .Where(action => action is not null)
                .Cast<DesktopAction>()
                .ToList() ?? [];

            actions = ApplyPlannerSafeguards(
                actions,
                dto.PointInstruction,
                dto.InterpretedUserGoal ?? "",
                dto.ResolvedContextSummary ?? "");

            return new AssistantPlanResponse
            {
                SpokenResponse = NormalizeSpokenResponse(dto.SpokenResponse, rawJson),
                InterpretedUserGoal = dto.InterpretedUserGoal ?? "",
                ResolvedContextSummary = dto.ResolvedContextSummary ?? "",
                TargetResolutionConfidence = dto.TargetResolutionConfidence,
                NeedsConfirmation = dto.NeedsConfirmation,
                ConfirmationReason = dto.ConfirmationReason,
                PointInstruction = dto.PointInstruction,
                Plan = new DesktopActionPlan
                {
                    Actions = actions,
                    SuccessChecks = dto.Plan?.SuccessChecks ?? []
                }
            };
        }
        catch (Exception exception)
        {
            TansyWindowsLogger.LogException("ClaudeDesktopPlanningClient.ParsePlanResponse", exception);
            AssistantPlanResponse? repairedResponse = TryRepairNonStrictJson(rawJson);
            if (repairedResponse is not null)
            {
                return repairedResponse;
            }

            return FallbackResponse(rawJson);
        }
    }

    internal static DesktopAction? MapAction(ActionDto dto)
    {
        string actionTypeName = !string.IsNullOrWhiteSpace(dto.ActionType)
            ? dto.ActionType
            : dto.TypeAlias ?? "";

        if (!Enum.TryParse(actionTypeName, true, out DesktopActionType actionType))
        {
            TansyWindowsLogger.Log($"ClaudeDesktopPlanningClient: unknown action type '{actionTypeName}', skipping.");
            return null;
        }

        DesktopActionTarget? target = null;
        if (dto.Target is not null)
        {
            if (!Enum.TryParse(dto.Target.Kind, true, out TargetKind targetKind))
            {
                targetKind = TargetKind.app;
            }

            target = new DesktopActionTarget
            {
                Kind = targetKind,
                AppName = dto.Target.AppName,
                WindowTitle = dto.Target.WindowTitle,
                ProcessName = dto.Target.ProcessName,
                WindowHandleHint = dto.Target.WindowHandleHint,
                AutomationId = dto.Target.AutomationId,
                ElementName = dto.Target.ElementName,
                ControlType = dto.Target.ControlType,
                AncestorWindowTitle = dto.Target.AncestorWindowTitle,
                AppWorkflowName = dto.Target.AppWorkflowName
            };
        }

        return new DesktopAction
        {
            ActionType = actionType,
            Target = target,
            Text = dto.Text,
            Url = dto.Url,
            // Planners often put the search words in "text", which used to discard the whole action.
            Query = string.IsNullOrWhiteSpace(dto.Query) && IsQueryAction(actionType) ? dto.Text : dto.Query,
            Keys = dto.Keys,
            HistoryId = dto.HistoryId,
            LineNumber = dto.Line,
            ReplacesLine = dto.ReplaceLine,
            VolumePercent = dto.VolumePercent,
            VolumeDelta = dto.VolumeDelta,
            Mute = dto.Mute,
            DisplayNumber = dto.DisplayNumber,
            SuccessCheck = dto.SuccessCheck,
            AppCommandName = dto.AppCommandName,
            WorkflowName = dto.WorkflowName,
            FallbackKeys = dto.FallbackKeys,
            Light = actionType != DesktopActionType.set_light ? null : new LightChange
            {
                LightNames = dto.Lights ?? [],
                TurnOn = dto.TurnOn,
                BrightnessPercent = dto.BrightnessPercent,
                BrightnessDelta = dto.BrightnessDelta,
                Color = dto.Color,
                ColorTemperatureKelvin = dto.ColorTemperature
            },
            Tv = actionType != DesktopActionType.control_tv ? null : new TvCommand
            {
                Name = dto.Command ?? "",
                Query = dto.Query ?? dto.Text ?? "",
                Year = dto.Year,
                VolumePercent = dto.VolumePercent,
                VolumeDelta = dto.VolumeDelta,
                Mute = dto.Mute
            },
            CoordinateX = dto.Coordinates?.X,
            CoordinateY = dto.Coordinates?.Y,
            CoordinateScreenNumber = dto.Coordinates?.Screen
        };
    }

    private static bool IsQueryAction(DesktopActionType actionType) =>
        actionType is DesktopActionType.play_media_query
            or DesktopActionType.search_my_things
            or DesktopActionType.browser_search
            or DesktopActionType.browser_open_youtube_video;

    private static AssistantPlanResponse FallbackResponse(string rawText)
    {
        string spoken = ExtractSpokenResponse(rawText);
        return new AssistantPlanResponse
        {
            SpokenResponse = spoken,
            InterpretedUserGoal = "",
            ResolvedContextSummary = "cloud planner fallback",
            TargetResolutionConfidence = 0.2,
            Plan = DesktopActionPlan.Empty,
            NeedsConfirmation = false
        };
    }

    private static string ExtractJsonObject(string text)
    {
        int start = text.IndexOf('{');
        int end = text.LastIndexOf('}');
        if (start >= 0 && end > start)
        {
            return text[start..(end + 1)];
        }

        return text;
    }

    private static string SanitizeJson(string text)
    {
        string sanitized = text.Trim();
        sanitized = sanitized.Replace("```json", "", StringComparison.OrdinalIgnoreCase);
        sanitized = sanitized.Replace("```", "", StringComparison.OrdinalIgnoreCase);
        sanitized = sanitized.Replace("\r", "", StringComparison.Ordinal);

        int firstBraceIndex = sanitized.IndexOf('{');
        int lastBraceIndex = sanitized.LastIndexOf('}');
        if (firstBraceIndex >= 0 && lastBraceIndex > firstBraceIndex)
        {
            sanitized = sanitized[firstBraceIndex..(lastBraceIndex + 1)];
        }

        return sanitized.Trim();
    }

    private static AssistantPlanResponse? TryRepairNonStrictJson(string rawJson)
    {
        try
        {
            string repairedJson = rawJson.Trim();
            repairedJson = repairedJson.Replace("\\\"", "\"", StringComparison.Ordinal);
            repairedJson = repairedJson.Replace("â€œ", "\"", StringComparison.Ordinal);
            repairedJson = repairedJson.Replace("â€", "\"", StringComparison.Ordinal);
            repairedJson = repairedJson.Replace("â€™", "'", StringComparison.Ordinal);
            repairedJson = repairedJson.Replace(",}", "}", StringComparison.Ordinal);
            repairedJson = repairedJson.Replace(",]", "]", StringComparison.Ordinal);
            repairedJson = SanitizeJson(repairedJson);

            PlanResponseDto? dto = JsonSerializer.Deserialize<PlanResponseDto>(repairedJson, JsonOptions);
            if (dto is null)
            {
                return null;
            }

            List<DesktopAction> actions = dto.Plan?.Actions?
                .Select(MapAction)
                .Where(action => action is not null)
                .Cast<DesktopAction>()
                .ToList() ?? [];

            actions = ApplyPlannerSafeguards(
                actions,
                dto.PointInstruction,
                dto.InterpretedUserGoal ?? "",
                dto.ResolvedContextSummary ?? "");

            return new AssistantPlanResponse
            {
                SpokenResponse = NormalizeSpokenResponse(dto.SpokenResponse, rawJson),
                InterpretedUserGoal = dto.InterpretedUserGoal ?? "",
                ResolvedContextSummary = dto.ResolvedContextSummary ?? "",
                TargetResolutionConfidence = dto.TargetResolutionConfidence,
                NeedsConfirmation = dto.NeedsConfirmation,
                ConfirmationReason = dto.ConfirmationReason,
                PointInstruction = dto.PointInstruction,
                Plan = new DesktopActionPlan
                {
                    Actions = actions,
                    SuccessChecks = dto.Plan?.SuccessChecks ?? []
                }
            };
        }
        catch (Exception exception)
        {
            TansyWindowsLogger.LogException("ClaudeDesktopPlanningClient.TryRepairNonStrictJson", exception);
            return null;
        }
    }

    private static string ExtractSpokenResponse(string rawText)
    {
        Match spokenResponseMatch = Regex.Match(
            rawText,
            "\"spokenResponse\"\\s*:\\s*\"(?<spoken>(?:\\\\.|[^\"])*)\"",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);

        if (spokenResponseMatch.Success)
        {
            string spoken = spokenResponseMatch.Groups["spoken"].Value;
            spoken = spoken.Replace("\\\"", "\"", StringComparison.Ordinal);
            spoken = spoken.Replace("\\n", " ", StringComparison.Ordinal);
            spoken = spoken.Replace("\\r", " ", StringComparison.Ordinal);
            return spoken.Trim();
        }

        return rawText.Length > 300 ? rawText[..300] : rawText;
    }

    internal static string ExtractStreamingPreview(string rawText)
    {
        string spokenResponse = ExtractSpokenResponse(rawText);
        return spokenResponse.StartsWith("{", StringComparison.Ordinal) ? "" : spokenResponse;
    }

    private static string NormalizeSpokenResponse(string? spokenResponse, string rawText)
    {
        string normalizedSpokenResponse = string.IsNullOrWhiteSpace(spokenResponse)
            ? ExtractSpokenResponse(rawText)
            : spokenResponse.Trim();

        if (normalizedSpokenResponse.StartsWith("{", StringComparison.Ordinal))
        {
            return ExtractSpokenResponse(normalizedSpokenResponse);
        }

        return normalizedSpokenResponse;
    }

    private static List<DesktopAction> ApplyPlannerSafeguards(
        List<DesktopAction> actions,
        string? pointInstruction,
        string interpretedUserGoal,
        string resolvedContextSummary)
    {
        (int x, int y, int? screenNumber, string? label)? parsedPoint = TryParsePointInstruction(pointInstruction);
        List<DesktopAction> filteredActions = [];

        foreach (DesktopAction action in actions)
        {
            if (action.ActionType == DesktopActionType.press_keys && (action.Keys is null || action.Keys.Length == 0))
            {
                continue;
            }

            if (action.ActionType == DesktopActionType.open_url
                && LooksLikeUnsafeBrowserScript(action.Url))
            {
                if (parsedPoint is { } unsafeScriptPoint)
                {
                    filteredActions.Add(CreateCoordinateClickAction(action, unsafeScriptPoint));
                }

                continue;
            }

            if (parsedPoint is { } point
                && IsClickLikeAction(action.ActionType)
                && action.CoordinateX is null
                && action.CoordinateY is null)
            {
                filteredActions.Add(CloneActionWithCoordinates(action, point));
                continue;
            }

            filteredActions.Add(action);
        }

        filteredActions = ApplyNoteOverlayGuard(filteredActions, interpretedUserGoal, resolvedContextSummary);

        if (parsedPoint is { } fallbackPoint
            && ShouldForceVisibleClick(filteredActions, interpretedUserGoal, resolvedContextSummary))
        {
            filteredActions.Insert(0, CreateCoordinateClickAction(filteredActions.FirstOrDefault(), fallbackPoint));
            filteredActions.RemoveAll(action => action.ActionType == DesktopActionType.open_url && IsLikelySearchOrNavigationFallback(action));
        }

        return filteredActions;
    }

    private static bool ShouldForceVisibleClick(
        List<DesktopAction> actions,
        string interpretedUserGoal,
        string resolvedContextSummary)
    {
        string combinedText = $"{interpretedUserGoal} {resolvedContextSummary}".ToLowerInvariant();
        bool isVisibleBrowserClickIntent =
            combinedText.Contains("first video", StringComparison.Ordinal)
            || combinedText.Contains("thumbnail", StringComparison.Ordinal)
            || combinedText.Contains("visible", StringComparison.Ordinal)
            || combinedText.Contains("on the page", StringComparison.Ordinal)
            || combinedText.Contains("youtube", StringComparison.Ordinal) && combinedText.Contains("click", StringComparison.Ordinal)
            || combinedText.Contains("visual studio code", StringComparison.Ordinal) && combinedText.Contains("open file", StringComparison.Ordinal)
            || combinedText.Contains("vs code", StringComparison.Ordinal) && combinedText.Contains("open file", StringComparison.Ordinal)
            || combinedText.Contains("file called", StringComparison.Ordinal) && combinedText.Contains("visible", StringComparison.Ordinal);

        if (!isVisibleBrowserClickIntent)
        {
            return false;
        }

        return actions.All(action =>
            action.ActionType is not DesktopActionType.click_ui_element
            and not DesktopActionType.click_visible_target
            and not DesktopActionType.interact_with_app
            and not DesktopActionType.select_app_command
            and not DesktopActionType.open_new_document
            and not DesktopActionType.run_app_workflow);
    }

    private static bool IsLikelySearchOrNavigationFallback(DesktopAction action)
    {
        if (action.ActionType is DesktopActionType.browser_search or DesktopActionType.browser_open_youtube_video)
        {
            return true;
        }

        if (action.ActionType != DesktopActionType.open_url || string.IsNullOrWhiteSpace(action.Url))
        {
            return false;
        }

        return action.Url.Contains("search_query=", StringComparison.OrdinalIgnoreCase)
            || action.Url.Contains("/results?", StringComparison.OrdinalIgnoreCase)
            || action.Url.Contains("google.com/search", StringComparison.OrdinalIgnoreCase)
            || LooksLikeUnsafeBrowserScript(action.Url);
    }

    private static bool IsClickLikeAction(DesktopActionType actionType)
    {
        return actionType is DesktopActionType.click_ui_element
            or DesktopActionType.click_visible_target
            or DesktopActionType.interact_with_app
            or DesktopActionType.select_app_command;
    }

    private static List<DesktopAction> ApplyNoteOverlayGuard(
        List<DesktopAction> actions,
        string interpretedUserGoal,
        string resolvedContextSummary)
    {
        if (actions.All(action => action.ActionType != DesktopActionType.show_note))
        {
            return actions;
        }

        string combinedText = $"{interpretedUserGoal} {resolvedContextSummary}".ToLowerInvariant();
        bool shouldKeepNote =
            combinedText.Contains("teach", StringComparison.Ordinal)
            || combinedText.Contains("explain", StringComparison.Ordinal)
            || combinedText.Contains("study", StringComparison.Ordinal)
            || combinedText.Contains("plan", StringComparison.Ordinal)
            || combinedText.Contains("checklist", StringComparison.Ordinal)
            || combinedText.Contains("summary", StringComparison.Ordinal)
            || combinedText.Contains("note", StringComparison.Ordinal)
            || combinedText.Contains("learn", StringComparison.Ordinal);

        if (shouldKeepNote)
        {
            return actions;
        }

        return actions.Where(action => action.ActionType != DesktopActionType.show_note).ToList();
    }

    private static DesktopAction CloneActionWithCoordinates(
        DesktopAction action,
        (int x, int y, int? screenNumber, string? label) point)
    {
        return new DesktopAction
        {
            ActionType = action.ActionType,
            Target = action.Target,
            Text = action.Text,
            Url = action.Url,
            Query = action.Query,
            Keys = action.Keys,
            VolumePercent = action.VolumePercent,
            VolumeDelta = action.VolumeDelta,
            Mute = action.Mute,
            DisplayNumber = action.DisplayNumber,
            SuccessCheck = action.SuccessCheck,
            AppCommandName = action.AppCommandName,
            WorkflowName = action.WorkflowName,
            FallbackKeys = action.FallbackKeys,
            CoordinateX = point.x,
            CoordinateY = point.y,
            CoordinateScreenNumber = point.screenNumber
        };
    }

    private static DesktopAction CreateCoordinateClickAction(
        DesktopAction? templateAction,
        (int x, int y, int? screenNumber, string? label) point)
    {
        DesktopActionTarget? target = templateAction?.Target ?? new DesktopActionTarget
        {
            Kind = TargetKind.browser_tab,
            AppName = "brave",
            WindowTitle = null,
            ProcessName = null,
            WindowHandleHint = null,
            AutomationId = null,
            ElementName = point.label,
            ControlType = "Custom",
            AncestorWindowTitle = null,
            AppWorkflowName = null
        };

        return new DesktopAction
        {
            ActionType = DesktopActionType.click_visible_target,
            Target = target,
            Text = null,
            Url = null,
            Query = null,
            Keys = null,
            VolumePercent = null,
            VolumeDelta = null,
            Mute = null,
            DisplayNumber = null,
            SuccessCheck = templateAction?.SuccessCheck ?? "button_invoked",
            AppCommandName = templateAction?.AppCommandName,
            WorkflowName = templateAction?.WorkflowName,
            FallbackKeys = templateAction?.FallbackKeys,
            CoordinateX = point.x,
            CoordinateY = point.y,
            CoordinateScreenNumber = point.screenNumber
        };
    }

    private static (int x, int y, int? screenNumber, string? label)? TryParsePointInstruction(string? pointInstruction)
    {
        if (string.IsNullOrWhiteSpace(pointInstruction))
        {
            return null;
        }

        Match pointMatch = Regex.Match(
            pointInstruction,
            @"\[POINT:(?<x>\d+)(?:,|:)(?<y>\d+):(?<label>.*?)(?::screen(?<screen>\d+))?\]",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);

        if (!pointMatch.Success
            || !int.TryParse(pointMatch.Groups["x"].Value, out int x)
            || !int.TryParse(pointMatch.Groups["y"].Value, out int y))
        {
            return null;
        }

        int? screenNumber = int.TryParse(pointMatch.Groups["screen"].Value, out int parsedScreenNumber)
            ? parsedScreenNumber
            : null;

        string? label = string.IsNullOrWhiteSpace(pointMatch.Groups["label"].Value)
            ? null
            : pointMatch.Groups["label"].Value.Trim();

        return (x, y, screenNumber, label);
    }

    internal static bool LooksLikeUnsafeBrowserScript(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        return url.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase)
            || url.Contains("document.querySelector", StringComparison.OrdinalIgnoreCase)
            || url.Contains(".click()", StringComparison.OrdinalIgnoreCase)
            || url.Contains("querySelectorAll", StringComparison.OrdinalIgnoreCase);
    }

    private static List<object> BuildMessages(DesktopPlanningRequest request)
    {
        List<object> messages = [];

        foreach (ConversationHistoryEntry conversationHistoryEntry in request.ConversationHistory)
        {
            messages.Add(new { role = "user", content = conversationHistoryEntry.UserPlaceholder });
            messages.Add(new { role = "assistant", content = conversationHistoryEntry.AssistantResponse });
        }

        List<object> contentBlocks = [];
        foreach (CompanionScreenCapture screenCapture in request.Observation.ScreenCaptures)
        {
            contentBlocks.Add(new
            {
                type = "image",
                source = new
                {
                    type = "base64",
                    media_type = "image/jpeg",
                    data = Convert.ToBase64String(screenCapture.ImageData)
                }
            });
            contentBlocks.Add(new { type = "text", text = screenCapture.Label });
        }

        contentBlocks.Add(new { type = "text", text = BuildObservationText(request.Observation) });
        contentBlocks.Add(new { type = "text", text = BuildMemoryText(request) });
        contentBlocks.Add(new { type = "text", text = $"raw transcript: {request.RawTranscriptText}" });
        contentBlocks.Add(new { type = "text", text = $"normalized transcript (ACT ON THIS): {request.TranscriptText}" });

        messages.Add(new { role = "user", content = contentBlocks });
        return messages;
    }

    internal static string BuildObservationText(DesktopObservation observation)
    {
        StringBuilder stringBuilder = new();
        stringBuilder.AppendLine("=== desktop state ===");
        stringBuilder.AppendLine($"previous execution: {observation.PreviousExecutionSummary}");
        stringBuilder.AppendLine($"displays: {observation.DisplayCount}");
        stringBuilder.AppendLine($"system volume: {observation.SystemVolume.VolumePercent}%{(observation.SystemVolume.IsMuted ? " (muted)" : "")}");
        if (observation.ScreenCaptures.Count > 0)
        {
            stringBuilder.AppendLine("screen captures:");
            foreach (CompanionScreenCapture screenCapture in observation.ScreenCaptures)
            {
                stringBuilder.AppendLine(
                    $"  - {screenCapture.ScreenId}: device {screenCapture.DeviceName}, primary={screenCapture.IsPrimary}, " +
                    $"planner {screenCapture.PlannerPixelWidth}x{screenCapture.PlannerPixelHeight}, " +
                    $"physical {screenCapture.PixelWidth}x{screenCapture.PixelHeight}, " +
                    $"logical {screenCapture.LogicalWidth}x{screenCapture.LogicalHeight}, " +
                    $"dpi {screenCapture.DpiX}x{screenCapture.DpiY}, " +
                    $"virtual origin ({screenCapture.VirtualLeft},{screenCapture.VirtualTop}), scale {screenCapture.ScaleFactor:0.00}");
            }
        }

        if (observation.ForegroundWindow is not null)
        {
            stringBuilder.AppendLine($"foreground window: {observation.ForegroundWindow.Title} ({observation.ForegroundWindow.ProcessName})");
        }

        if (observation.OpenWindows.Count > 0)
        {
            stringBuilder.AppendLine("open windows:");
            foreach (WindowInfo window in observation.OpenWindows.Take(20))
            {
                string state = window.IsMinimized ? "[minimized]" : window.IsMaximized ? "[maximized]" : "";
                stringBuilder.AppendLine($"  - {window.Title} ({window.ProcessName}) {state}".TrimEnd());
            }
        }

        if (observation.InstalledAppMatches.Count > 0)
        {
            stringBuilder.AppendLine("installed apps matching query:");
            foreach (InstalledApp installedApp in observation.InstalledAppMatches)
            {
                stringBuilder.AppendLine($"  - {installedApp.DisplayName} at {installedApp.ExecutablePath}");
            }
        }

        if (observation.ActiveMediaSessions.Count > 0)
        {
            stringBuilder.AppendLine("active media sessions:");
            foreach (MediaSessionInfo mediaSession in observation.ActiveMediaSessions)
            {
                string track = mediaSession.Title is not null ? $" - '{mediaSession.Title}'" : "";
                stringBuilder.AppendLine($"  - {mediaSession.AppName}{track} ({(mediaSession.IsPlaying ? "playing" : "paused")})");
            }
        }

        if (observation.BrowserCandidates.Count > 0)
        {
            stringBuilder.AppendLine("available browsers:");
            foreach (BrowserInfo browser in observation.BrowserCandidates)
            {
                string flags = string.Join(", ", new[]
                {
                    browser.IsDefault ? "default" : null,
                    browser.IsRunning ? "running" : null
                }.Where(flag => flag is not null));
                stringBuilder.AppendLine($"  - {browser.Name}{(flags.Length > 0 ? $" ({flags})" : "")}");
            }
        }

        AppendWindowUiSummary(stringBuilder, "active window ui summary", observation.ActiveWindowUiSummary);
        AppendWindowUiSummary(stringBuilder, "target window ui summary", observation.TargetWindowUiSummary);

        if (observation.KnownWorkflowStates.Count > 0)
        {
            stringBuilder.AppendLine("known workflow states:");
            foreach (string workflowState in observation.KnownWorkflowStates)
            {
                stringBuilder.AppendLine($"  - {workflowState}");
            }
        }

        if (observation.BrowserPage is { } page && !string.IsNullOrWhiteSpace(page.PageTitle))
        {
            stringBuilder.AppendLine("=== current browser page ===");
            stringBuilder.AppendLine($"title: {page.PageTitle}");
            if (!string.IsNullOrWhiteSpace(page.PageUrl))
            {
                stringBuilder.AppendLine($"url: {page.PageUrl}");
            }

            if (page.HeadingHierarchy.Count > 0)
            {
                stringBuilder.AppendLine($"headings: {string.Join(" > ", page.HeadingHierarchy.Take(8))}");
            }

            if (!string.IsNullOrWhiteSpace(page.VisibleTextContent))
            {
                stringBuilder.AppendLine($"visible text (first 1500 chars): {page.VisibleTextContent[..Math.Min(page.VisibleTextContent.Length, 1500)]}");
            }
        }

        return stringBuilder.ToString();
    }

    internal static string BuildMemoryText(DesktopPlanningRequest request)
    {
        StringBuilder stringBuilder = new();
        stringBuilder.AppendLine("=== understanding and memory ===");
        stringBuilder.AppendLine($"runtime: {request.RuntimeCapabilityProfile.RuntimeMode} / {request.RuntimeCapabilityProfile.QualitySummary}");
        stringBuilder.AppendLine($"planner mode: {request.PlannerMode}");
        stringBuilder.AppendLine($"context window mode: {request.ContextWindowMode}");
        stringBuilder.AppendLine($"token saving mode: {request.TokenSavingModeEnabled}");
        stringBuilder.AppendLine($"reused task context: {request.ReusedTaskContext}");
        stringBuilder.AppendLine($"screen selection mode: {request.ScreenSelectionMode}");
        stringBuilder.AppendLine($"transcript confidence: {request.TranscriptConfidence:0.00}");
        stringBuilder.AppendLine($"interpreted intent: {request.InterpretedIntentSummary}");
        stringBuilder.AppendLine($"conversation summary: {request.ConversationSummary}");
        stringBuilder.AppendLine($"current task goal: {request.TaskMemory.CurrentGoal}");
        stringBuilder.AppendLine($"active app: {request.TaskMemory.ActiveAppName}");
        stringBuilder.AppendLine($"active window: {request.TaskMemory.ActiveWindowTitle}");
        stringBuilder.AppendLine($"active document: {request.TaskMemory.ActiveDocumentTitle}");
        stringBuilder.AppendLine($"target website: {request.TaskMemory.TargetWebsite}");
        stringBuilder.AppendLine($"target media item: {request.TaskMemory.TargetMediaItem}");
        stringBuilder.AppendLine($"last action summary: {request.TaskMemory.LastActionSummary}");
        stringBuilder.AppendLine($"preferred browser: {request.LongTermMemory.PreferredBrowser}");
        stringBuilder.AppendLine($"preferred music app: {request.LongTermMemory.PreferredMusicApp}");

        if (request.RecentTurns.Count > 0)
        {
            stringBuilder.AppendLine("recent turns:");
            foreach (TurnMemory turnMemory in request.RecentTurns.TakeLast(4))
            {
                stringBuilder.AppendLine($"  - {turnMemory.NormalizedTranscript} => {turnMemory.OutcomeSummary}");
            }
        }

        return stringBuilder.ToString();
    }

    private static void AppendWindowUiSummary(StringBuilder stringBuilder, string label, WindowUiSummary? windowUiSummary)
    {
        if (windowUiSummary is null)
        {
            return;
        }

        stringBuilder.AppendLine($"{label}:");
        stringBuilder.AppendLine($"  - app: {windowUiSummary.AppName}");
        stringBuilder.AppendLine($"  - title: {windowUiSummary.WindowTitle}");
        stringBuilder.AppendLine($"  - editable document surface: {windowUiSummary.HasEditableDocumentSurface}");
        stringBuilder.AppendLine($"  - blank document control: {windowUiSummary.HasBlankDocumentControl}");
        stringBuilder.AppendLine($"  - address bar present: {windowUiSummary.HasAddressBar}");
        stringBuilder.AppendLine($"  - new tab control present: {windowUiSummary.HasNewTabControl}");

        if (windowUiSummary.RibbonOrToolbarSummary.Count > 0)
        {
            stringBuilder.AppendLine($"  - ribbon/toolbar: {string.Join(", ", windowUiSummary.RibbonOrToolbarSummary)}");
        }

        if (windowUiSummary.TopLevelActionableElements.Count > 0)
        {
            stringBuilder.AppendLine("  - actionable elements:");
            foreach (UiElementInfo element in windowUiSummary.TopLevelActionableElements.Take(10))
            {
                stringBuilder.AppendLine($"    * {element.Name} [{element.ControlType}] id={element.AutomationId}");
            }
        }
    }

    private sealed class PlanResponseDto
    {
        [JsonPropertyName("spokenResponse")]
        public string? SpokenResponse { get; set; }

        [JsonPropertyName("interpretedUserGoal")]
        public string? InterpretedUserGoal { get; set; }

        [JsonPropertyName("resolvedContextSummary")]
        public string? ResolvedContextSummary { get; set; }

        [JsonPropertyName("targetResolutionConfidence")]
        public double TargetResolutionConfidence { get; set; } = 0.5;

        [JsonPropertyName("needsConfirmation")]
        public bool NeedsConfirmation { get; set; }

        [JsonPropertyName("confirmationReason")]
        public string? ConfirmationReason { get; set; }

        [JsonPropertyName("pointInstruction")]
        public string? PointInstruction { get; set; }

        [JsonPropertyName("plan")]
        public PlanDto? Plan { get; set; }
    }

    private sealed class PlanDto
    {
        [JsonPropertyName("actions")]
        public List<ActionDto>? Actions { get; set; }

        [JsonPropertyName("successChecks")]
        public List<string>? SuccessChecks { get; set; }
    }

    internal sealed class ActionDto
    {
        [JsonPropertyName("actionType")]
        public string ActionType { get; set; } = "";

        [JsonPropertyName("type")]
        public string? TypeAlias { get; set; }

        [JsonPropertyName("target")]
        public TargetDto? Target { get; set; }

        [JsonPropertyName("text")]
        public string? Text { get; set; }

        [JsonPropertyName("url")]
        public string? Url { get; set; }

        [JsonPropertyName("query")]
        public string? Query { get; set; }

        [JsonPropertyName("keys")]
        public string[]? Keys { get; set; }

        [JsonPropertyName("historyId")]
        public int? HistoryId { get; set; }

        [JsonPropertyName("line")]
        public int? Line { get; set; }

        [JsonPropertyName("replaceLine")]
        public bool ReplaceLine { get; set; }

        [JsonPropertyName("volumePercent")]
        public int? VolumePercent { get; set; }

        [JsonPropertyName("volumeDelta")]
        public int? VolumeDelta { get; set; }

        [JsonPropertyName("mute")]
        public bool? Mute { get; set; }

        [JsonPropertyName("displayNumber")]
        public int? DisplayNumber { get; set; }

        [JsonPropertyName("successCheck")]
        public string? SuccessCheck { get; set; }

        [JsonPropertyName("appCommandName")]
        public string? AppCommandName { get; set; }

        [JsonPropertyName("workflowName")]
        public string? WorkflowName { get; set; }

        [JsonPropertyName("fallbackKeys")]
        public string[]? FallbackKeys { get; set; }

        [JsonPropertyName("lights")]
        public string[]? Lights { get; set; }

        [JsonPropertyName("turnOn")]
        public bool? TurnOn { get; set; }

        [JsonPropertyName("brightnessPercent")]
        public int? BrightnessPercent { get; set; }

        [JsonPropertyName("brightnessDelta")]
        public int? BrightnessDelta { get; set; }

        [JsonPropertyName("color")]
        public string? Color { get; set; }

        [JsonPropertyName("colorTemperature")]
        public int? ColorTemperature { get; set; }

        [JsonPropertyName("command")]
        public string? Command { get; set; }

        [JsonPropertyName("year")]
        public int? Year { get; set; }

        [JsonPropertyName("coordinates")]
        public CoordinatesDto? Coordinates { get; set; }
    }

    internal sealed class TargetDto
    {
        [JsonPropertyName("kind")]
        public string Kind { get; set; } = "app";

        [JsonPropertyName("appName")]
        public string? AppName { get; set; }

        [JsonPropertyName("windowTitle")]
        public string? WindowTitle { get; set; }

        [JsonPropertyName("processName")]
        public string? ProcessName { get; set; }

        [JsonPropertyName("windowHandleHint")]
        public long? WindowHandleHint { get; set; }

        [JsonPropertyName("automationId")]
        public string? AutomationId { get; set; }

        [JsonPropertyName("elementName")]
        public string? ElementName { get; set; }

        [JsonPropertyName("controlType")]
        public string? ControlType { get; set; }

        [JsonPropertyName("ancestorWindowTitle")]
        public string? AncestorWindowTitle { get; set; }

        [JsonPropertyName("appWorkflowName")]
        public string? AppWorkflowName { get; set; }
    }

    internal sealed class CoordinatesDto
    {
        [JsonPropertyName("x")]
        public int? X { get; set; }

        [JsonPropertyName("y")]
        public int? Y { get; set; }

        [JsonPropertyName("screen")]
        public int? Screen { get; set; }
    }
}
