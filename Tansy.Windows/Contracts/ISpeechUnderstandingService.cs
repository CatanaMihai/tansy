using Tansy.Windows.Models;
using Tansy.Windows.Models.Assistant;
using Tansy.Windows.Models.Memory;

namespace Tansy.Windows.Contracts;

public interface ISpeechUnderstandingService
{
    SpeechUnderstandingResult UnderstandTranscript(
        FinalTranscriptResult finalTranscriptResult,
        TaskMemory taskMemory,
        LongTermMemory longTermMemory);
}
