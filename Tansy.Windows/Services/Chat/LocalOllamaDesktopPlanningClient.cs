using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Tansy.Windows.Configuration;
using Tansy.Windows.Contracts;
using Tansy.Windows.Infrastructure;
using Tansy.Windows.Models;
using Tansy.Windows.Models.Desktop;
using Tansy.Windows.Models.Memory;

namespace Tansy.Windows.Services.Chat;

public sealed class LocalOllamaDesktopPlanningClient : IDesktopPlanningClient
{
    private static readonly string PlannerSystemPrompt = """
        you are tansy, a voice-first windows desktop agent. given the user's voice request, desktop state, task memory, and lightweight ui summaries, output ONLY a JSON object.

        output format (no markdown, no extra text):
        {
          "spokenResponse":"...",
          "interpretedUserGoal":"...",
          "resolvedContextSummary":"...",
          "targetResolutionConfidence":0.75,
          "needsConfirmation":false,
          "confirmationReason":null,
          "pointInstruction":null,
          "plan":{"actions":[],"successChecks":[]}
        }

        each action:
        {
          "actionType":"open_app",
          "target":{
            "kind":"app",
            "appName":"notepad",
            "windowTitle":null,
            "processName":null,
            "windowHandleHint":null,
            "automationId":null,
            "elementName":null,
            "controlType":null,
            "ancestorWindowTitle":null,
            "appWorkflowName":null
          },
          "text":null,
          "url":null,
          "query":null,
          "keys":null,
          "volumePercent":null,
          "volumeDelta":null,
          "mute":null,
          "displayNumber":null,
          "successCheck":null,
          "appCommandName":null,
          "workflowName":null,
          "fallbackKeys":null
        }

        allowed actionType values:
        open_app, focus_window, move_window_to_display, minimize_window, minimize_all_windows, restore_window, maximize_window, close_window, open_url, browser_search, browser_open_youtube_video, switch_browser_tab, click_visible_target, scroll_surface, type_text, press_keys, set_system_volume, media_play_pause, media_next, media_previous, play_media_query, interact_with_app, open_new_document, click_ui_element, set_focused_text, select_app_command, run_app_workflow

        deterministic workflow ids:
        word_new_document, notepad_new_document, browser_new_tab, outlook_new_email_draft, outlook_new_calendar_event, vscode_quick_open

        rules:
        - if the target ui summary already shows "Blank document", prefer open_new_document, click_ui_element, select_app_command, or run_app_workflow
        - if the user wants a new word document, prefer run_app_workflow or open_new_document for word
        - if the user wants a new browser tab, prefer run_app_workflow with browser_new_tab
        - if the user wants to draft an email in outlook, prefer run_app_workflow with outlook_new_email_draft
        - if the user wants to create a calendar event in outlook, prefer run_app_workflow with outlook_new_calendar_event and put the requested date/time text into action.text when available
        - if the user wants quick open or file search in visual studio code, prefer click_visible_target with coordinates when the file is already visible; otherwise prefer run_app_workflow with vscode_quick_open
        - if the user wants to take notes in word/notepad, prefer set_focused_text when the editable target is clear, otherwise open_new_document first
        - if the user wants text typed into a specific document/control, prefer set_focused_text when the editable target is clear
        - for "scroll down", "scroll up", "scroll the page", or "scroll this tab", prefer scroll_surface or press_keys with PageDown, PageUp, Space, or Shift+Space. do NOT open_url or search
        - NEVER output javascript: urls, dom snippets, css selectors, or code inside open_url, browser_search, type_text, or query fields
        - if the user wants something already visible on the current browser page clicked or played, do NOT search again and do NOT navigate away. prefer click_visible_target with coordinates plus pointInstruction
        - if the user wants a visible or background browser tab, prefer switch_browser_tab
        - if you reference a visible video, tab, button, or thumbnail from the screenshot, include action.coordinates on the click_visible_target action using the transmitted screenshot pixel space for that screen image
        - if no action is needed, return empty actions
        - always include spokenResponse
        """;

    private readonly HttpClient httpClient;
    private readonly LocalRuntimeOptions localRuntimeOptions;

    public LocalOllamaDesktopPlanningClient(LocalRuntimeOptions localRuntimeOptions)
    {
        this.localRuntimeOptions = localRuntimeOptions;
        httpClient = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
    }

    public async Task<AssistantPlanResponse> PlanActionsAsync(
        DesktopPlanningRequest request,
        Action<ChatStreamUpdate> onNarrationUpdate,
        CancellationToken cancellationToken)
    {
        string userMessage = BuildUserMessage(request);

        object requestBody = new
        {
            model = localRuntimeOptions.OllamaModel,
            stream = true,
            messages = new[]
            {
                new { role = "system", content = PlannerSystemPrompt },
                new { role = "user", content = userMessage }
            }
        };

        using HttpRequestMessage httpRequest = new(
            HttpMethod.Post,
            $"{localRuntimeOptions.OllamaBaseUrl.TrimEnd('/')}/api/chat");
        httpRequest.Content = JsonContent.Create(requestBody);

        using HttpResponseMessage response = await httpClient.SendAsync(
            httpRequest,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);

        response.EnsureSuccessStatusCode();

        using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        using StreamReader reader = new(stream);

        StringBuilder accumulated = new();

        while (!reader.EndOfStream && !cancellationToken.IsCancellationRequested)
        {
            string? line = await reader.ReadLineAsync(cancellationToken);
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            try
            {
                using JsonDocument doc = JsonDocument.Parse(line);
                if (doc.RootElement.TryGetProperty("message", out JsonElement msgEl)
                    && msgEl.TryGetProperty("content", out JsonElement contentEl))
                {
                    string? chunk = contentEl.GetString();
                    if (chunk is not null)
                    {
                        accumulated.Append(chunk);
                        onNarrationUpdate(new ChatStreamUpdate { FullText = ExtractStreamingPreview(accumulated.ToString()) });
                    }
                }

                if (doc.RootElement.TryGetProperty("done", out JsonElement doneEl) && doneEl.GetBoolean())
                {
                    break;
                }
            }
            catch
            {
                // skip malformed lines
            }
        }

        string rawJson = accumulated.ToString().Trim();
        return ParseOrFallback(rawJson);
    }

    private static AssistantPlanResponse ParseOrFallback(string rawJson)
    {
        string json = SanitizeJson(ExtractJsonObject(rawJson));

        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            return ParseStructuredResponse(doc.RootElement, rawJson);
        }
        catch (Exception ex)
        {
            TansyWindowsLogger.LogException("LocalOllamaDesktopPlanningClient.ParseOrFallback", ex);
            AssistantPlanResponse? repairedResponse = TryRepairNonStrictJson(rawJson);
            if (repairedResponse is not null)
            {
                return repairedResponse;
            }

            return new AssistantPlanResponse
            {
                SpokenResponse = NormalizeSpokenResponse(null, rawJson),
                Plan = DesktopActionPlan.Empty,
                NeedsConfirmation = false,
                InterpretedUserGoal = "",
                ResolvedContextSummary = "local planner fallback",
                TargetResolutionConfidence = 0.2
            };
        }
    }

    private static AssistantPlanResponse ParseStructuredResponse(JsonElement root, string rawJson)
    {
        string spoken = root.TryGetProperty("spokenResponse", out JsonElement spokenEl)
            ? spokenEl.GetString() ?? rawJson
            : rawJson;
        string interpretedUserGoal = root.TryGetProperty("interpretedUserGoal", out JsonElement goalEl)
            ? goalEl.GetString() ?? ""
            : "";
        string resolvedContextSummary = root.TryGetProperty("resolvedContextSummary", out JsonElement contextEl)
            ? contextEl.GetString() ?? ""
            : "";
        double targetResolutionConfidence = root.TryGetProperty("targetResolutionConfidence", out JsonElement confidenceEl)
            && confidenceEl.ValueKind == JsonValueKind.Number
            ? confidenceEl.GetDouble()
            : 0.45;

        bool needsConfirmation = root.TryGetProperty("needsConfirmation", out JsonElement confirmEl)
            && confirmEl.ValueKind is JsonValueKind.True or JsonValueKind.False
            && confirmEl.GetBoolean();

        string? pointInstruction = root.TryGetProperty("pointInstruction", out JsonElement pointInstructionElement)
            ? pointInstructionElement.GetString()
            : null;

        List<DesktopAction> actions = [];
        List<string> successChecks = [];
        if (root.TryGetProperty("plan", out JsonElement planEl)
            && planEl.ValueKind == JsonValueKind.Object)
        {
            if (planEl.TryGetProperty("actions", out JsonElement actionsEl)
                && actionsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement actionEl in actionsEl.EnumerateArray())
                {
                    DesktopAction? action = TryParseAction(actionEl);
                    if (action is not null)
                    {
                        actions.Add(action);
                    }
                }
            }

            if (planEl.TryGetProperty("successChecks", out JsonElement checksEl)
                && checksEl.ValueKind == JsonValueKind.Array)
            {
                successChecks = checksEl.EnumerateArray()
                    .Select(check => check.GetString() ?? "")
                    .Where(check => !string.IsNullOrWhiteSpace(check))
                    .ToList();
            }
        }

        actions = ApplyPlannerSafeguards(actions, pointInstruction, interpretedUserGoal, resolvedContextSummary);

        return new AssistantPlanResponse
        {
            SpokenResponse = NormalizeSpokenResponse(spoken, rawJson),
            NeedsConfirmation = needsConfirmation,
            InterpretedUserGoal = interpretedUserGoal,
            ResolvedContextSummary = resolvedContextSummary,
            TargetResolutionConfidence = targetResolutionConfidence,
            PointInstruction = pointInstruction,
            Plan = new DesktopActionPlan { Actions = actions, SuccessChecks = successChecks }
        };
    }

    private static DesktopAction? TryParseAction(JsonElement actionElement)
    {
        try
        {
            string? actionTypeString = actionElement.TryGetProperty("actionType", out JsonElement actionTypeElement)
                ? actionTypeElement.GetString()
                : null;
            if (actionTypeString is null || !Enum.TryParse(actionTypeString, true, out DesktopActionType actionType))
            {
                return null;
            }

            DesktopActionTarget? target = null;
            if (actionElement.TryGetProperty("target", out JsonElement targetElement) && targetElement.ValueKind == JsonValueKind.Object)
            {
                string kindString = targetElement.TryGetProperty("kind", out JsonElement kindElement)
                    ? kindElement.GetString() ?? "app"
                    : "app";
                Enum.TryParse(kindString, true, out TargetKind targetKind);
                target = new DesktopActionTarget
                {
                    Kind = targetKind,
                    AppName = targetElement.TryGetProperty("appName", out JsonElement appNameElement) ? appNameElement.GetString() : null,
                    WindowTitle = targetElement.TryGetProperty("windowTitle", out JsonElement windowTitleElement) ? windowTitleElement.GetString() : null,
                    ProcessName = targetElement.TryGetProperty("processName", out JsonElement processNameElement) ? processNameElement.GetString() : null,
                    WindowHandleHint = targetElement.TryGetProperty("windowHandleHint", out JsonElement windowHandleElement)
                        && windowHandleElement.ValueKind == JsonValueKind.Number
                        ? windowHandleElement.GetInt64()
                        : null,
                    AutomationId = targetElement.TryGetProperty("automationId", out JsonElement automationIdElement) ? automationIdElement.GetString() : null,
                    ElementName = targetElement.TryGetProperty("elementName", out JsonElement elementNameElement) ? elementNameElement.GetString() : null,
                    ControlType = targetElement.TryGetProperty("controlType", out JsonElement controlTypeElement) ? controlTypeElement.GetString() : null,
                    AncestorWindowTitle = targetElement.TryGetProperty("ancestorWindowTitle", out JsonElement ancestorTitleElement) ? ancestorTitleElement.GetString() : null,
                    AppWorkflowName = targetElement.TryGetProperty("appWorkflowName", out JsonElement workflowElement) ? workflowElement.GetString() : null
                };
            }

            return new DesktopAction
            {
                ActionType = actionType,
                Target = target,
                Text = actionElement.TryGetProperty("text", out JsonElement textElement) ? textElement.GetString() : null,
                Url = actionElement.TryGetProperty("url", out JsonElement urlElement) ? urlElement.GetString() : null,
                Query = actionElement.TryGetProperty("query", out JsonElement queryElement) ? queryElement.GetString() : null,
                Keys = actionElement.TryGetProperty("keys", out JsonElement keysElement) && keysElement.ValueKind == JsonValueKind.Array
                    ? keysElement.EnumerateArray().Select(key => key.GetString()!).Where(key => key is not null).ToArray()
                    : null,
                VolumePercent = actionElement.TryGetProperty("volumePercent", out JsonElement volumePercentElement) && volumePercentElement.ValueKind == JsonValueKind.Number ? volumePercentElement.GetInt32() : null,
                VolumeDelta = actionElement.TryGetProperty("volumeDelta", out JsonElement volumeDeltaElement) && volumeDeltaElement.ValueKind == JsonValueKind.Number ? volumeDeltaElement.GetInt32() : null,
                Mute = actionElement.TryGetProperty("mute", out JsonElement muteElement) && muteElement.ValueKind == JsonValueKind.True ? true
                    : actionElement.TryGetProperty("mute", out JsonElement muteElementTwo) && muteElementTwo.ValueKind == JsonValueKind.False ? false : null,
                DisplayNumber = actionElement.TryGetProperty("displayNumber", out JsonElement displayNumberElement) && displayNumberElement.ValueKind == JsonValueKind.Number ? displayNumberElement.GetInt32() : null,
                SuccessCheck = actionElement.TryGetProperty("successCheck", out JsonElement successCheckElement) ? successCheckElement.GetString() : null,
                AppCommandName = actionElement.TryGetProperty("appCommandName", out JsonElement appCommandElement) ? appCommandElement.GetString() : null,
                WorkflowName = actionElement.TryGetProperty("workflowName", out JsonElement workflowNameElement) ? workflowNameElement.GetString() : null,
                FallbackKeys = actionElement.TryGetProperty("fallbackKeys", out JsonElement fallbackKeysElement) && fallbackKeysElement.ValueKind == JsonValueKind.Array
                    ? fallbackKeysElement.EnumerateArray().Select(key => key.GetString()!).Where(key => key is not null).ToArray()
                    : null,
                CoordinateX = actionElement.TryGetProperty("coordinates", out JsonElement coordinatesElement)
                    && coordinatesElement.ValueKind == JsonValueKind.Object
                    && coordinatesElement.TryGetProperty("x", out JsonElement coordinateXElement)
                    && coordinateXElement.ValueKind == JsonValueKind.Number
                        ? coordinateXElement.GetInt32()
                        : null,
                CoordinateY = actionElement.TryGetProperty("coordinates", out JsonElement coordinatesElementTwo)
                    && coordinatesElementTwo.ValueKind == JsonValueKind.Object
                    && coordinatesElementTwo.TryGetProperty("y", out JsonElement coordinateYElement)
                    && coordinateYElement.ValueKind == JsonValueKind.Number
                        ? coordinateYElement.GetInt32()
                        : null,
                CoordinateScreenNumber = actionElement.TryGetProperty("coordinates", out JsonElement coordinatesElementThree)
                    && coordinatesElementThree.ValueKind == JsonValueKind.Object
                    && coordinatesElementThree.TryGetProperty("screen", out JsonElement coordinateScreenElement)
                    && coordinateScreenElement.ValueKind == JsonValueKind.Number
                        ? coordinateScreenElement.GetInt32()
                        : null
            };
        }
        catch (Exception ex)
        {
            TansyWindowsLogger.LogException("LocalOllamaDesktopPlanningClient.TryParseAction", ex);
            return null;
        }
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

            using JsonDocument repairedDocument = JsonDocument.Parse(repairedJson);
            return ParseStructuredResponse(repairedDocument.RootElement, rawJson);
        }
        catch (Exception exception)
        {
            TansyWindowsLogger.LogException("LocalOllamaDesktopPlanningClient.TryRepairNonStrictJson", exception);
            return null;
        }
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

    private static string ExtractStreamingPreview(string rawText)
    {
        string spokenResponse = ExtractSpokenResponse(rawText);
        return spokenResponse.StartsWith("{", StringComparison.Ordinal) ? "" : spokenResponse;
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

            if (action.ActionType == DesktopActionType.open_url && LooksLikeUnsafeBrowserScript(action.Url))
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

        if (parsedPoint is { } fallbackPoint && ShouldForceVisibleClick(filteredActions, interpretedUserGoal, resolvedContextSummary))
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

    private static bool LooksLikeUnsafeBrowserScript(string? url)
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

    private static string BuildUserMessage(DesktopPlanningRequest request)
    {
        StringBuilder stringBuilder = new();
        stringBuilder.AppendLine($"planner mode: {request.PlannerMode}");
        stringBuilder.AppendLine($"desktop state: {request.Observation.OpenWindows.Count} windows open, volume {request.Observation.SystemVolume.VolumePercent}%");
        stringBuilder.AppendLine($"runtime mode: {request.RuntimeCapabilityProfile.RuntimeMode}, quality: {request.RuntimeCapabilityProfile.QualitySummary}");
        stringBuilder.AppendLine($"context window mode: {request.ContextWindowMode}");
        stringBuilder.AppendLine($"token saving mode: {request.TokenSavingModeEnabled}");
        stringBuilder.AppendLine($"reused task context: {request.ReusedTaskContext}");
        stringBuilder.AppendLine($"screen selection mode: {request.ScreenSelectionMode}");
        stringBuilder.AppendLine($"transcript confidence: {request.TranscriptConfidence:0.00}");
        stringBuilder.AppendLine($"interpreted intent: {request.InterpretedIntentSummary}");
        stringBuilder.AppendLine($"conversation summary: {request.ConversationSummary}");
        stringBuilder.AppendLine($"current task memory: app={request.TaskMemory.ActiveAppName}; window={request.TaskMemory.ActiveWindowTitle}; document={request.TaskMemory.ActiveDocumentTitle}; site={request.TaskMemory.TargetWebsite}; media={request.TaskMemory.TargetMediaItem}; last action={request.TaskMemory.LastActionSummary}");
        if (request.Observation.ScreenCaptures.Count > 0)
        {
            stringBuilder.AppendLine("screen captures:");
            foreach (CompanionScreenCapture screenCapture in request.Observation.ScreenCaptures)
            {
                stringBuilder.AppendLine(
                    $"- {screenCapture.ScreenId}: device={screenCapture.DeviceName}; primary={screenCapture.IsPrimary}; " +
                    $"planner={screenCapture.PlannerPixelWidth}x{screenCapture.PlannerPixelHeight}; " +
                    $"physical={screenCapture.PixelWidth}x{screenCapture.PixelHeight}; " +
                    $"logical={screenCapture.LogicalWidth}x{screenCapture.LogicalHeight}; " +
                    $"dpi={screenCapture.DpiX}x{screenCapture.DpiY}; " +
                    $"origin=({screenCapture.VirtualLeft},{screenCapture.VirtualTop}); scale={screenCapture.ScaleFactor:0.00}");
            }
        }

        if (request.Observation.InstalledAppMatches.Count > 0)
        {
            stringBuilder.AppendLine("relevant installed apps: " + string.Join(", ", request.Observation.InstalledAppMatches.Select(app => app.DisplayName)));
        }

        if (request.Observation.ActiveMediaSessions.Count > 0)
        {
            stringBuilder.AppendLine("active media: " + string.Join(", ", request.Observation.ActiveMediaSessions.Select(session => session.AppName)));
        }

        AppendWindowUiSummary(stringBuilder, "active window ui", request.Observation.ActiveWindowUiSummary);
        AppendWindowUiSummary(stringBuilder, "target window ui", request.Observation.TargetWindowUiSummary);

        if (request.Observation.KnownWorkflowStates.Count > 0)
        {
            stringBuilder.AppendLine("known workflow states: " + string.Join(", ", request.Observation.KnownWorkflowStates));
        }

        if (request.RecentTurns.Count > 0)
        {
            stringBuilder.AppendLine("recent turns:");
            foreach (TurnMemory turn in request.RecentTurns.TakeLast(3))
            {
                stringBuilder.AppendLine($"- {turn.NormalizedTranscript} => {turn.OutcomeSummary}");
            }
        }

        stringBuilder.AppendLine($"user request: {request.TranscriptText}");
        return stringBuilder.ToString();
    }

    private static void AppendWindowUiSummary(StringBuilder stringBuilder, string label, WindowUiSummary? windowUiSummary)
    {
        if (windowUiSummary is null)
        {
            return;
        }

        stringBuilder.AppendLine($"{label}: app={windowUiSummary.AppName}; title={windowUiSummary.WindowTitle}; editable={windowUiSummary.HasEditableDocumentSurface}; blank_document={windowUiSummary.HasBlankDocumentControl}; address_bar={windowUiSummary.HasAddressBar}; new_tab={windowUiSummary.HasNewTabControl}");
        if (windowUiSummary.TopLevelActionableElements.Count > 0)
        {
            stringBuilder.AppendLine("actionable elements: " + string.Join(", ",
                windowUiSummary.TopLevelActionableElements.Take(8)
                    .Select(element => $"{element.Name}[{element.ControlType}]")));
        }
    }
}
