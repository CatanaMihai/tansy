using Tansy.Windows.Services.Chat.Subscription;

namespace Tansy.Windows.Contracts;

public interface ISubscriptionCliRunner : IDisposable
{
    // Lets a runner do slow startup work ahead of the next request that uses this system prompt.
    void PrepareForNextRequest(string systemPrompt);

    Task<string> RunAsync(
        SubscriptionPrompt subscriptionPrompt,
        Action<string> onAccumulatedTextUpdated,
        CancellationToken cancellationToken);
}
