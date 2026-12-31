using Tansy.Windows.Contracts;
using Tansy.Windows.Models;

namespace Tansy.Windows.Services.Speech;

// Something that may have been the wake word. It is certain when it can be trusted even if Whisper
// is unable to check it.
public sealed record WakeCandidate(WakeCall Call, double Confidence, bool IsCertain);

public abstract class WakeWordDetector(string wakeWord, IMicrophone microphone)
{
    public event Action<WakeWordDetector, WakeCandidate>? CandidateNoticed;

    protected string WakeWord { get; } = wakeWord;
    protected IMicrophone Microphone { get; } = microphone;

    public abstract void Start();
    public abstract void Stop();

    protected void ReportCandidate(long start, long end, double confidence, double certainConfidence) =>
        CandidateNoticed?.Invoke(
            this,
            new WakeCandidate(new WakeCall(WakeWord, Math.Max(0, start), end), confidence, confidence >= certainConfidence));
}
