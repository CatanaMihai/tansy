using Tansy.Windows.Models.Assistant;
using Tansy.Windows.Models.Desktop;
using Tansy.Windows.Models.Memory;

namespace Tansy.Windows.Contracts;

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
