using System.Diagnostics;
using Clicky.Windows.Contracts;
using Clicky.Windows.Infrastructure;
using Clicky.Windows.Models;
using Clicky.Windows.Models.Desktop;

namespace Clicky.Windows.Services.Chat.Subscription;

public sealed class SubscriptionDesktopPlanningClient : IDesktopPlanningClient
{
    private readonly ISubscriptionCliRunner subscriptionCliRunner;

    public SubscriptionDesktopPlanningClient(ISubscriptionCliRunner initializedSubscriptionCliRunner)
    {
        subscriptionCliRunner = initializedSubscriptionCliRunner;
        subscriptionCliRunner.PrepareForNextRequest(SubscriptionAssistantPrompt.SystemPrompt);
    }

    public async Task<AssistantPlanResponse> PlanActionsAsync(
        DesktopPlanningRequest request,
        Action<ChatStreamUpdate> onNarrationUpdate,
        CancellationToken cancellationToken)
    {
        CompanionScreenCapture? closeUp = request.Observation.Reading?.CloseUp;
        SubscriptionPrompt subscriptionPrompt = new()
        {
            SystemPrompt = SubscriptionAssistantPrompt.SystemPrompt,
            ScreenCaptures = closeUp is null ? request.Observation.ScreenCaptures : [.. request.Observation.ScreenCaptures, closeUp],
            UserText = SubscriptionAssistantPrompt.BuildUserText(request)
        };

        Stopwatch planningStopwatch = Stopwatch.StartNew();
        string partialSpokenResponse = "";
        void HandlePartialReply(string partialReplyText)
        {
            string updatedSpokenResponse = SubscriptionReplyParser.ExtractPartialSpokenResponse(partialReplyText);
            if (updatedSpokenResponse.Length > partialSpokenResponse.Length)
            {
                partialSpokenResponse = updatedSpokenResponse;
                onNarrationUpdate(new ChatStreamUpdate
                {
                    FullText = partialSpokenResponse,
                    CanBeSpokenNow = SubscriptionReplyParser.IsAnswerOnly(partialReplyText)
                });
            }
        }

        try
        {
            for (int attempt = 0; attempt < 2; attempt += 1)
            {
                string replyText = await subscriptionCliRunner.RunAsync(subscriptionPrompt, HandlePartialReply, cancellationToken);
                ClickyWindowsLogger.Log(
                    $"SubscriptionDesktopPlanningClient: reply after {planningStopwatch.ElapsedMilliseconds} ms = {replyText}");

                AssistantPlanResponse? planResponse = SubscriptionReplyParser.Parse(replyText);
                if (planResponse is not null)
                {
                    return planResponse.LookUpQuestion.Length > 0 && planResponse.Plan.Actions.Count == 0
                        ? await LookUpAsync(planResponse, onNarrationUpdate, cancellationToken)
                        : planResponse;
                }

                if (partialSpokenResponse.Length > 0)
                {
                    // Some of it may already have been said out loud, so asking again would repeat it.
                    break;
                }
            }

            return new AssistantPlanResponse
            {
                SpokenResponse = partialSpokenResponse.Length > 0
                    ? partialSpokenResponse
                    : "Sorry, I lost my train of thought there. Could you ask me again?",
                Plan = DesktopActionPlan.Empty
            };
        }
        finally
        {
            subscriptionCliRunner.PrepareForNextRequest(SubscriptionAssistantPrompt.SystemPrompt);
        }
    }

    // Runs separately because giving web search to the main request made it slower and made it
    // search for things that were already on screen.
    private async Task<AssistantPlanResponse> LookUpAsync(
        AssistantPlanResponse planResponse,
        Action<ChatStreamUpdate> onNarrationUpdate,
        CancellationToken cancellationToken)
    {
        onNarrationUpdate(new ChatStreamUpdate { FullText = "", IsSearchingWeb = true });
        string answer = await subscriptionCliRunner.RunAsync(
            new SubscriptionPrompt
            {
                SystemPrompt = SubscriptionAssistantPrompt.BuildLookUpSystemPrompt(),
                ScreenCaptures = [],
                UserText = $"Now: {DateTime.Now:dddd d MMMM yyyy, HH:mm}{Environment.NewLine}Question: {planResponse.LookUpQuestion}",
                CanSearchWeb = true
            },
            _ => { },
            cancellationToken);
        ClickyWindowsLogger.Log($"SubscriptionDesktopPlanningClient: looked up '{planResponse.LookUpQuestion}' = {answer}");

        return new AssistantPlanResponse
        {
            SpokenResponse = answer.Trim(),
            InterpretedUserGoal = planResponse.InterpretedUserGoal,
            FactsToRemember = planResponse.FactsToRemember,
            FactsToForget = planResponse.FactsToForget,
            Plan = DesktopActionPlan.Empty
        };
    }
}
