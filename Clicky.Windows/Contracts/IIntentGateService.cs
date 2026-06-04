using Clicky.Windows.Models.Assistant;
using Clicky.Windows.Models.Desktop;
using Clicky.Windows.Models.Memory;

namespace Clicky.Windows.Contracts;

public interface IIntentGateService
{
    Task<IntentGateDecision> EvaluateAsync(
        SpeechUnderstandingResult speechUnderstandingResult,
        DesktopObservation observation,
        TaskMemory taskMemory,
        LongTermMemory longTermMemory,
        bool isContinuousConversationRunning,
        CancellationToken cancellationToken);
}
