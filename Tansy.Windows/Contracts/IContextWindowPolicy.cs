using Tansy.Windows.Models;
using Tansy.Windows.Models.Assistant;
using Tansy.Windows.Models.Desktop;
using Tansy.Windows.Models.Memory;

namespace Tansy.Windows.Contracts;

public interface IContextWindowPolicy
{
    ContextWindowSnapshot Build(
        SpeechUnderstandingResult speechUnderstandingResult,
        DesktopObservation observation,
        TaskMemory taskMemory,
        LongTermMemory longTermMemory,
        IReadOnlyList<TurnMemory> sessionTurns,
        IReadOnlyList<ConversationHistoryEntry> conversationHistory,
        bool isContinuousConversationRunning);
}
