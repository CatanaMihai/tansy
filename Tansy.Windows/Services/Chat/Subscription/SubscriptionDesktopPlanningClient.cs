using System.Diagnostics;
using System.Text.RegularExpressions;
using Tansy.Windows.Contracts;
using Tansy.Windows.Infrastructure;
using Tansy.Windows.Models;
using Tansy.Windows.Models.Board;
using Tansy.Windows.Models.Desktop;

namespace Tansy.Windows.Services.Chat.Subscription;

public sealed partial class SubscriptionDesktopPlanningClient : IDesktopPlanningClient
{
    // Silence for longer than this feels as if Tansy has not heard.
    private static readonly TimeSpan QuietThinkingTime = TimeSpan.FromSeconds(6);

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
            ScreenCaptures = [.. request.Observation.ScreenCaptures, .. new[] { closeUp, request.Board?.Picture }.OfType<CompanionScreenCapture>()],
            UserText = SubscriptionAssistantPrompt.BuildUserText(request),
            NeedsCarefulThought = request.Board is not null || LessonPattern().IsMatch(request.RawTranscriptText)
        };

        Stopwatch planningStopwatch = Stopwatch.StartNew();
        string partialSpokenResponse = "";
        bool isAnswerOnly = false;
        bool hasAllWords = false;
        int drawnItemCount = 0;
        int checkedLength = 0;
        using CancellationTokenSource answerStarted = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        void HandlePartialReply(string partialReplyText)
        {
            string updatedSpokenResponse = BoardPointerReader.TakeOut(
                SubscriptionReplyParser.ExtractPartialSpokenResponse(partialReplyText, out bool isComplete),
                out IReadOnlyList<BoardPointer> pointers);
            if (partialReplyText.Length > 0)
            {
                answerStarted.Cancel();
            }
            if (updatedSpokenResponse.Length > partialSpokenResponse.Length || (isComplete && !hasAllWords))
            {
                partialSpokenResponse = updatedSpokenResponse;
                hasAllWords = isComplete;
                isAnswerOnly = SubscriptionReplyParser.IsAnswerOnly(partialReplyText);
                onNarrationUpdate(new ChatStreamUpdate
                {
                    FullText = partialSpokenResponse,
                    CanBeSpokenNow = isAnswerOnly,
                    HasAllWords = isComplete,
                    Pointers = pointers
                });
            }

            // A drawing grows while Tansy is already explaining it. Only a closing bracket can
            // complete another item.
            bool mayHaveNewItem = partialReplyText.AsSpan(Math.Min(checkedLength, partialReplyText.Length)).Contains('}');
            checkedLength = partialReplyText.Length;
            if (isAnswerOnly && hasAllWords && mayHaveNewItem
                && BoardReplyReader.ReadPartial(partialReplyText) is { } drawing && drawing.Items.Count > drawnItemCount)
            {
                drawnItemCount = drawing.Items.Count;
                onNarrationUpdate(new ChatStreamUpdate { FullText = partialSpokenResponse, Board = drawing });
            }
        }

        if (subscriptionPrompt.NeedsCarefulThought)
        {
            _ = ReportLongThoughtAsync();
        }

        async Task ReportLongThoughtAsync()
        {
            try
            {
                await Task.Delay(QuietThinkingTime, answerStarted.Token);
                onNarrationUpdate(new ChatStreamUpdate { FullText = "", IsThinkingLonger = true });
            }
            catch (OperationCanceledException)
            {
                // The answer came first.
            }
        }

        try
        {
            for (int attempt = 0; attempt < 2; attempt += 1)
            {
                string replyText = await subscriptionCliRunner.RunAsync(subscriptionPrompt, HandlePartialReply, cancellationToken);
                TansyWindowsLogger.Log(
                    $"SubscriptionDesktopPlanningClient: reply after {planningStopwatch.ElapsedMilliseconds} ms = {replyText}");

                AssistantPlanResponse? planResponse = SubscriptionReplyParser.Parse(replyText);
                if (planResponse is not null)
                {
                    return planResponse.LookUpQuestion.Length > 0 && planResponse.Plan.Actions.Count == 0
                        ? await LookUpAsync(planResponse, onNarrationUpdate, cancellationToken)
                        : planResponse;
                }

                if (isAnswerOnly)
                {
                    // Some of it may already have been said out loud, so asking again would repeat it.
                    break;
                }

                // The words belong to actions that could not be read, so "Edge is up" would not be true.
                partialSpokenResponse = "";
                hasAllWords = false;
                checkedLength = 0;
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
            answerStarted.Cancel();
            subscriptionCliRunner.PrepareForNextRequest(SubscriptionAssistantPrompt.SystemPrompt);
        }
    }

    // Requests that usually end in a drawing or a guide. A wrong guess only costs a little time.
    [GeneratedRegex(@"\b(board|whiteboard|draw|sketch|diagram|graph|plot|explain|teach|walk me through|understand|code|script|step by step)\b", RegexOptions.IgnoreCase)]
    private static partial Regex LessonPattern();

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
        TansyWindowsLogger.Log($"SubscriptionDesktopPlanningClient: looked up '{planResponse.LookUpQuestion}' = {answer}");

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
