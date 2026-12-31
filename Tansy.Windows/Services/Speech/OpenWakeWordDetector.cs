using System.Threading.Channels;
using Tansy.Windows.Contracts;
using Tansy.Windows.Infrastructure;

namespace Tansy.Windows.Services.Speech;

// Finds the wake word with an openWakeWord model, which was trained on calls over music, speech
// and noise.
public sealed class OpenWakeWordDetector : WakeWordDetector
{
    // Very low, so that a faint call is noticed. Whisper rejects the false alarms.
    private const float WorthCheckingScore = 0.02f;
    private const float ClearScore = 0.5f;
    private const float ScoreWithoutCheck = 0.7f;
    // The score often passes the limit halfway through the word.
    private const int ChunksToFinishWord = 3;
    private const int ChunksBetweenChecks = 8;
    private const int CallLength = OpenWakeWordModel.SampleRate * 16 / 10;

    private readonly string modelFolderPath;
    private Channel<(short[] Audio, long End)>? pendingAudio;
    private long expectedPosition;

    public OpenWakeWordDetector(string wakeWord, string initializedModelFolderPath, IMicrophone microphone)
        : base(wakeWord, microphone)
    {
        modelFolderPath = initializedModelFolderPath;
    }

    public override void Start()
    {
        OpenWakeWordModel model = new(modelFolderPath, WakeWord);
        // Detection runs apart from the microphone, so it can never delay the sound.
        pendingAudio = Channel.CreateBounded<(short[], long)>(new BoundedChannelOptions(100) { FullMode = BoundedChannelFullMode.DropOldest });
        expectedPosition = Microphone.Position;
        ChannelReader<(short[], long)> reader = pendingAudio.Reader;
        _ = Task.Run(() => DetectAsync(model, reader));
        Microphone.AudioAvailable += HandleAudio;
    }

    public override void Stop()
    {
        Microphone.AudioAvailable -= HandleAudio;
        pendingAudio?.Writer.TryComplete();
    }

    private void HandleAudio(short[] audio)
    {
        expectedPosition += audio.Length;
        pendingAudio?.Writer.TryWrite((audio, expectedPosition));
    }

    private async Task DetectAsync(OpenWakeWordModel model, ChannelReader<(short[] Audio, long End)> reader)
    {
        using OpenWakeWordModel ownedModel = model;
        try
        {
            short[] chunk = new short[OpenWakeWordModel.ChunkSize];
            int chunkLength = 0;
            CandidateTracker tracker = new();
            await foreach ((short[] audio, long end) in reader.ReadAllAsync())
            {
                for (int index = 0; index < audio.Length; index += 1)
                {
                    chunk[chunkLength] = audio[index];
                    chunkLength += 1;
                    if (chunkLength < chunk.Length)
                    {
                        continue;
                    }

                    chunkLength = 0;
                    if (tracker.ShouldCheck(model.Process(chunk), out float bestScore))
                    {
                        long position = end - audio.Length + index + 1;
                        ReportCandidate(position - CallLength, position, bestScore, ScoreWithoutCheck);
                    }
                }
            }
        }
        catch (Exception exception)
        {
            TansyWindowsLogger.LogException("OpenWakeWordDetector.DetectAsync", exception);
        }
    }

    // Decides which of the scores, one every 80 ms, deserve a check.
    private sealed class CandidateTracker
    {
        private int chunksSinceNoticed = -1;
        private int chunksUntilNextCheck;
        private float bestScore;
        private bool wasClear;

        public bool ShouldCheck(float score, out float checkedScore)
        {
            checkedScore = 0;
            if (chunksUntilNextCheck > 0)
            {
                chunksUntilNextCheck -= 1;
                // The first check may have come too early in the word.
                bool becameClear = score >= ClearScore && !wasClear;
                if (!becameClear)
                {
                    return false;
                }
            }

            if (chunksSinceNoticed < 0 && score < WorthCheckingScore)
            {
                return false;
            }

            chunksSinceNoticed += 1;
            bestScore = Math.Max(bestScore, score);
            if (score < ClearScore && chunksSinceNoticed < ChunksToFinishWord)
            {
                return false;
            }

            checkedScore = bestScore;
            wasClear = bestScore >= ClearScore;
            chunksSinceNoticed = -1;
            bestScore = 0;
            chunksUntilNextCheck = ChunksBetweenChecks;
            return true;
        }
    }
}
