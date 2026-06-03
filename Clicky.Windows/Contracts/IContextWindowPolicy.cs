using Clicky.Windows.Models;
using Clicky.Windows.Models.Assistant;
using Clicky.Windows.Models.Desktop;
using Clicky.Windows.Models.Memory;

namespace Clicky.Windows.Contracts;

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
