using System.IO;
using System.Speech.AudioFormat;
using System.Speech.Recognition;
using Tansy.Windows.Contracts;
using Tansy.Windows.Services.Audio;

namespace Tansy.Windows.Services.Speech;

// Finds any wake word with the speech recognizer built into Windows. It is less good over other
// sound than OpenWakeWordDetector, which only knows the words it was trained for.
public sealed class WindowsSpeechWakeWordDetector : WakeWordDetector
{
    // The recognizer only knows the phrases below, so it hears "tansy" in songs, and a real "tansy"
    // over music often gets a low score. It is therefore only used to notice that something may
    // have been said, and Whisper decides: "fancy" and "can see" have scored above 0.9 for "tansy".
    private const float WorthCheckingConfidence = 0.3f;
    // Next to a better detector it only has to add the clearer calls.
    private const float WorthCheckingConfidenceAsBackup = 0.45f;
    // Ordinary speech passes this hundreds of times a day, so it only counts when nothing better is installed.
    private const float ConfidenceWithoutCheck = 0.9f;

    private readonly float minimumConfidence;
    private readonly double certainConfidence;
    private SpeechRecognitionEngine? recognitionEngine;
    private RecognizerStream? recognizerStream;

    public WindowsSpeechWakeWordDetector(string wakeWord, IMicrophone microphone, bool isBackup, bool canBeChecked)
        : base(wakeWord, microphone)
    {
        minimumConfidence = isBackup ? WorthCheckingConfidenceAsBackup : WorthCheckingConfidence;
        certainConfidence = isBackup || canBeChecked ? double.PositiveInfinity : ConfidenceWithoutCheck;
    }

    public override void Start()
    {
        recognitionEngine = CreateEngine();
        recognitionEngine.SpeechRecognized += HandleSpeechRecognized;
        recognizerStream = new RecognizerStream(Microphone);
        recognitionEngine.SetInputToAudioStream(
            recognizerStream,
            new SpeechAudioFormatInfo(WaveAudio.SampleRate, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
        recognitionEngine.RecognizeAsync(RecognizeMode.Multiple);
    }

    public override void Stop()
    {
        recognizerStream?.Dispose();
        recognizerStream = null;
        recognitionEngine?.RecognizeAsyncCancel();
        recognitionEngine?.Dispose();
        recognitionEngine = null;
    }

    private SpeechRecognitionEngine CreateEngine()
    {
        // Pick whichever recognizer is installed, such as en-GB on UK Windows.
        IReadOnlyCollection<RecognizerInfo> installed = SpeechRecognitionEngine.InstalledRecognizers();
        RecognizerInfo recognizer = installed.FirstOrDefault(candidate => candidate.Culture.TwoLetterISOLanguageName == "en")
            ?? installed.FirstOrDefault()
            ?? throw new InvalidOperationException("Windows has no speech recognizer installed.");
        SpeechRecognitionEngine engine = new(recognizer);
        GrammarBuilder phrases = new() { Culture = recognizer.Culture };
        phrases.Append(new Choices(WakeWord, $"hey {WakeWord}", $"{WakeWord} stop"));
        engine.LoadGrammar(new Grammar(phrases));
        return engine;
    }

    private void HandleSpeechRecognized(object? sender, SpeechRecognizedEventArgs e)
    {
        if (e.Result?.Audio is not { } audio || recognizerStream is not { } stream || e.Result.Confidence < minimumConfidence)
        {
            return;
        }

        long start = stream.FirstPosition + (long)(audio.AudioPosition.TotalSeconds * WaveAudio.SampleRate);
        long end = start + (long)(audio.Duration.TotalSeconds * WaveAudio.SampleRate);
        ReportCandidate(start, end, e.Result.Confidence, certainConfidence);
    }

    // The microphone as an endless stream, which is how the recognizer wants it.
    private sealed class RecognizerStream : Stream
    {
        private readonly IMicrophone microphone;
        private readonly object bytesLock = new();
        private readonly Queue<byte> unreadBytes = new();
        private bool isStopped;

        public RecognizerStream(IMicrophone initializedMicrophone)
        {
            microphone = initializedMicrophone;
            FirstPosition = microphone.Position;
            microphone.AudioAvailable += HandleAudio;
        }

        public long FirstPosition { get; }

        private void HandleAudio(short[] audio)
        {
            lock (bytesLock)
            {
                foreach (short sample in audio)
                {
                    unreadBytes.Enqueue((byte)(sample & 0xFF));
                    unreadBytes.Enqueue((byte)(sample >> 8));
                }

                Monitor.PulseAll(bytesLock);
            }
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            lock (bytesLock)
            {
                // The recognizer treats a short read as the end of the recording.
                while (unreadBytes.Count < count && !isStopped)
                {
                    Monitor.Wait(bytesLock, 500);
                }

                if (isStopped)
                {
                    return 0;
                }

                for (int index = 0; index < count; index += 1)
                {
                    buffer[offset + index] = unreadBytes.Dequeue();
                }

                return count;
            }
        }

        protected override void Dispose(bool disposing)
        {
            microphone.AudioAvailable -= HandleAudio;
            lock (bytesLock)
            {
                isStopped = true;
                Monitor.PulseAll(bytesLock);
            }

            base.Dispose(disposing);
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => -1;
        public override long Position { get => 0; set { } }
        public override long Seek(long offset, SeekOrigin origin) => 0;
        public override void Flush() { }
        public override void SetLength(long value) { }
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
