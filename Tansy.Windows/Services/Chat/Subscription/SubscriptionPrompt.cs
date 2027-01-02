using System.Text;
using Tansy.Windows.Models;

namespace Tansy.Windows.Services.Chat.Subscription;

public sealed class SubscriptionPrompt
{
    public required string SystemPrompt { get; init; }
    public required IReadOnlyList<CompanionScreenCapture> ScreenCaptures { get; init; }
    public required string UserText { get; init; }
    public bool CanSearchWeb { get; init; }
    // Worth a few more seconds of thinking, such as a lesson on the board.
    public bool NeedsCarefulThought { get; init; }

    // Each CLI call is a fresh session, so earlier turns are passed along as text.
    public static string FormatConversationHistory(IReadOnlyList<ConversationHistoryEntry> conversationHistory)
    {
        if (conversationHistory.Count == 0)
        {
            return "";
        }

        StringBuilder historyTextBuilder = new();
        historyTextBuilder.AppendLine("=== earlier conversation (context only, already handled) ===");
        foreach (ConversationHistoryEntry conversationHistoryEntry in conversationHistory)
        {
            historyTextBuilder.AppendLine($"user: {conversationHistoryEntry.UserPlaceholder}");
            historyTextBuilder.AppendLine($"assistant: {conversationHistoryEntry.AssistantResponse}");
        }

        return historyTextBuilder.ToString();
    }
}
