using Clicky.Windows.Models;
using Clicky.Windows.Models.Assistant;
using Clicky.Windows.Models.Memory;

namespace Clicky.Windows.Contracts;

public interface ISpeechUnderstandingService
{
    SpeechUnderstandingResult UnderstandTranscript(
        FinalTranscriptResult finalTranscriptResult,
        TaskMemory taskMemory,
        LongTermMemory longTermMemory);
}
