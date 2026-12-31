using System.Diagnostics;
using Clicky.Windows.Contracts;
using Clicky.Windows.Infrastructure;
using Clicky.Windows.Models;
using Clicky.Windows.Models.Desktop;

namespace Clicky.Windows.Services.Chat.Subscription;

// Uses the same planner prompt and response parsing as the Worker planner, so both modes
// support the same desktop actions. Only the way the model is reached differs.
public sealed class SubscriptionDesktopPlanningClient : IDesktopPlanningClient
{
    private readonly ISubscriptionCliRunner subscriptionCliRunner;

    public SubscriptionDesktopPlanningClient(ISubscriptionCliRunner initializedSubscriptionCliRunner)
    {
        subscriptionCliRunner = initializedSubscriptionCliRunner;
        subscriptionCliRunner.PrepareForNextRequest(ClaudeDesktopPlanningClient.PlannerSystemPrompt);
    }

    public async Task<AssistantPlanResponse> PlanActionsAsync(
        DesktopPlanningRequest request,
        Action<ChatStreamUpdate> onNarrationUpdate,
        CancellationToken cancellationToken)
    {
        SubscriptionPrompt subscriptionPrompt = new()
        {
            SystemPrompt = ClaudeDesktopPlanningClient.PlannerSystemPrompt,
            ScreenCaptures = request.Observation.ScreenCaptures,
            UserText = string.Join(
                Environment.NewLine,
                SubscriptionPrompt.FormatConversationHistory(request.ConversationHistory),
                ClaudeDesktopPlanningClient.BuildObservationText(request.Observation),
                ClaudeDesktopPlanningClient.BuildMemoryText(request),
                $"raw transcript: {request.RawTranscriptText}",
                $"normalized transcript (ACT ON THIS): {request.TranscriptText}")
        };

        Stopwatch planningStopwatch = Stopwatch.StartNew();
        try
        {
            string rawPlanJson = await subscriptionCliRunner.RunAsync(
                subscriptionPrompt,
                accumulatedText => onNarrationUpdate(new ChatStreamUpdate
                {
                    FullText = ClaudeDesktopPlanningClient.ExtractStreamingPreview(accumulatedText)
                }),
                cancellationToken);

            ClickyWindowsLogger.Log(
                $"SubscriptionDesktopPlanningClient: plan received after {planningStopwatch.ElapsedMilliseconds} ms = {rawPlanJson}");
            return ClaudeDesktopPlanningClient.ParsePlanResponse(rawPlanJson.Trim());
        }
        finally
        {
            subscriptionCliRunner.PrepareForNextRequest(ClaudeDesktopPlanningClient.PlannerSystemPrompt);
        }
    }
}
