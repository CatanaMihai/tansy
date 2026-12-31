using Clicky.Windows.Contracts;
using Clicky.Windows.Models;

namespace Clicky.Windows.Services.Chat.Subscription;

// ChatRequest.Model is ignored: the model comes from the subscription settings.
public sealed class SubscriptionChatClient(ISubscriptionCliRunner subscriptionCliRunner) : IChatClient
{
    public Task<string> StreamResponseAsync(
        ChatRequest chatRequest,
        Action<ChatStreamUpdate> onStreamUpdate,
        CancellationToken cancellationToken)
    {
        SubscriptionPrompt subscriptionPrompt = new()
        {
            SystemPrompt = chatRequest.SystemPrompt,
            ScreenCaptures = chatRequest.ScreenCaptures,
            UserText = SubscriptionPrompt.FormatConversationHistory(chatRequest.ConversationHistory) + chatRequest.UserPrompt
        };

        return subscriptionCliRunner.RunAsync(
            subscriptionPrompt,
            accumulatedText => onStreamUpdate(new ChatStreamUpdate { FullText = accumulatedText }),
            cancellationToken);
    }
}
