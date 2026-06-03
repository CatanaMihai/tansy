using Clicky.Windows.Models.Assistant;
using Clicky.Windows.Models.Desktop;
using Clicky.Windows.Models.Memory;

namespace Clicky.Windows.Contracts;

public interface IIntentGateService
{
    IntentGateDecision Evaluate(
        SpeechUnderstandingResult speechUnderstandingResult,
        DesktopObservation observation,
        TaskMemory taskMemory,
        bool isContinuousConversationRunning);
}
