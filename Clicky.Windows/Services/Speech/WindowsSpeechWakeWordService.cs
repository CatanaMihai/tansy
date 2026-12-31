using System.IO;
using System.Speech.AudioFormat;
using System.Speech.Recognition;
using Clicky.Windows.Contracts;
using Clicky.Windows.Infrastructure;
using Clicky.Windows.Services.Audio;
using NAudio.Wave;

namespace Clicky.Windows.Services.Speech;

// Wake-word detection using the built-in Windows speech recognizer (System.Speech /
// SAPI). This runs fully on-device and for free, so the microphone is never streamed
// to the cloud while merely waiting for the wake word. A tiny fixed grammar keeps
// accuracy high and CPU cost negligible.
public sealed class WindowsSpeechWakeWordService : IWakeWordService, IDisposable
{
    private readonly string wakeWord;
    private readonly string[] stopPhrases =
    [
        "clicky stop",
        "stop listening",
        "cancel that",
        "stop clicky"
    ];

    // The recognizer only knows the phrases above, so it hears "clicky" in songs, and a real "clicky"
    // over music often comes back as "stop clicky", or with a low score. It is therefore only used to
    // notice that something may have been said, and Whisper decides.
    private const float WorthCheckingConfidence = 0.3f;
    // Taken at its word only while the computer is silent. "Creepy" and "silky" also score above 0.9,
    // so during music every call is checked, which takes about a third of a second.
    private const float ClearConfidence = 0.9f;
    private const double ClearRoomSoundShare = 0.98;
    // Used when Whisper is missing or too slow to check. False alarms have reached 0.89.
    private const float UncheckedConfidence = 0.9f;
    private static readonly TimeSpan SilenceAroundWakeWord = TimeSpan.FromSeconds(0.5);

    // Below this, nearly all of the sound came from the computer's own speakers.
    private const double MinimumRoomSoundShare = 0.15;

    private SpeechRecognitionEngine? recognitionEngine;
    private EchoCancelledMicrophoneStream? microphoneStream;
    private bool isRunning;
    private bool isPaused;
    private readonly SemaphoreSlim checkLock = new(1, 1);
    private readonly WakeWordVerifier verifier;

    public event EventHandler? WakeWordDetected;
    public event EventHandler? StopPhraseDetected;

    public bool IsSupported { get; private set; } = true;
    public bool IsAssistantSpeaking { get; set; }

    public WindowsSpeechWakeWordService(string wakeWord, WakeWordVerifier wakeWordVerifier)
    {
        verifier = wakeWordVerifier;
        this.wakeWord = string.IsNullOrWhiteSpace(wakeWord) ? "clicky" : wakeWord.Trim().ToLowerInvariant();
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            recognitionEngine = CreateEngine();
            if (recognitionEngine is null)
            {
                IsSupported = false;
                return Task.CompletedTask;
            }

            recognitionEngine.SpeechRecognized += HandleSpeechRecognized;
            recognitionEngine.SpeechRecognitionRejected += HandleSpeechRejected;
            ConnectMicrophone(recognitionEngine);
            recognitionEngine.RecognizeAsync(RecognizeMode.Multiple);
            isRunning = true;
            isPaused = false;
            ClickyWindowsLogger.Log($"WindowsSpeechWakeWordService: started, wake word = '{wakeWord}'.");
        }
        catch (Exception exception)
        {
            IsSupported = false;
            ClickyWindowsLogger.LogException("WindowsSpeechWakeWordService.StartAsync", exception);
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        isRunning = false;
        try
        {
            if (recognitionEngine is not null)
            {
                recognitionEngine.SpeechRecognized -= HandleSpeechRecognized;
                recognitionEngine.SpeechRecognitionRejected -= HandleSpeechRejected;
                recognitionEngine.RecognizeAsyncCancel();
                microphoneStream?.Dispose();
                microphoneStream = null;
                recognitionEngine.Dispose();
                recognitionEngine = null;
            }
        }
        catch (Exception exception)
        {
            ClickyWindowsLogger.LogException("WindowsSpeechWakeWordService.StopAsync", exception);
        }

        return Task.CompletedTask;
    }

    private void ConnectMicrophone(SpeechRecognitionEngine engine)
    {
        EchoCancelledMicrophoneStream stream = new();
        try
        {
            stream.Start();
            engine.SetInputToAudioStream(stream, new SpeechAudioFormatInfo(EchoCanceller.SampleRate, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
            microphoneStream = stream;
        }
        catch (Exception exception)
        {
            // Still useful without echo removal, only easier to fool.
            ClickyWindowsLogger.LogException("WindowsSpeechWakeWordService.ConnectMicrophone", exception);
            stream.Dispose();
            engine.SetInputToDefaultAudioDevice();
        }
    }

    // Pausing keeps the recognizer from reacting while a full transcription turn is recording.
    public void Pause()
    {
        if (!isRunning || isPaused || recognitionEngine is null)
        {
            return;
        }

        try
        {
            if (microphoneStream is not null)
            {
                microphoneStream.IsPaused = true;
            }
            else
            {
                recognitionEngine.RecognizeAsyncCancel();
            }

            isPaused = true;
            ClickyWindowsLogger.Log("WindowsSpeechWakeWordService: paused.");
        }
        catch (Exception exception)
        {
            ClickyWindowsLogger.LogException("WindowsSpeechWakeWordService.Pause", exception);
        }
    }

    public void Resume()
    {
        if (!isRunning || !isPaused || recognitionEngine is null)
        {
            return;
        }

        try
        {
            if (microphoneStream is not null)
            {
                microphoneStream.IsPaused = false;
            }
            else
            {
                recognitionEngine.RecognizeAsync(RecognizeMode.Multiple);
            }

            isPaused = false;
            ClickyWindowsLogger.Log("WindowsSpeechWakeWordService: resumed.");
        }
        catch (Exception exception)
        {
            ClickyWindowsLogger.LogException("WindowsSpeechWakeWordService.Resume", exception);
        }
    }

    private SpeechRecognitionEngine? CreateEngine()
    {
        try
        {
            SpeechRecognitionEngine engine = CreateEngineForInstalledRecognizer();

            Choices phrases = new();
            phrases.Add(wakeWord);
            foreach (string stopPhrase in stopPhrases)
            {
                phrases.Add(stopPhrase);
            }

            GrammarBuilder grammarBuilder = new() { Culture = engine.RecognizerInfo.Culture };
            grammarBuilder.Append(phrases);

            Grammar grammar = new(grammarBuilder) { Name = "ClickyWakeGrammar" };
            engine.LoadGrammar(grammar);
            return engine;
        }
        catch (Exception exception)
        {
            ClickyWindowsLogger.LogException("WindowsSpeechWakeWordService.CreateEngine", exception);
            return null;
        }
    }

    // Pick whichever recognizer is actually installed (e.g. en-GB on UK Windows)
    // instead of hardcoding en-US, which throws on machines without it.
    private static SpeechRecognitionEngine CreateEngineForInstalledRecognizer()
    {
        try
        {
            RecognizerInfo? installed = SpeechRecognitionEngine.InstalledRecognizers()
                .FirstOrDefault(recognizer => recognizer.Culture.TwoLetterISOLanguageName == "en")
                ?? SpeechRecognitionEngine.InstalledRecognizers().FirstOrDefault();

            if (installed is not null)
            {
                ClickyWindowsLogger.Log($"WindowsSpeechWakeWordService: using recognizer '{installed.Culture.Name}' ({installed.Description}).");
                return new SpeechRecognitionEngine(installed);
            }
        }
        catch (Exception exception)
        {
            ClickyWindowsLogger.LogException("WindowsSpeechWakeWordService.CreateEngineForInstalledRecognizer", exception);
        }

        return new SpeechRecognitionEngine();
    }

    private async void HandleSpeechRecognized(object? sender, SpeechRecognizedEventArgs e)
    {
        if (e.Result is null || isPaused)
        {
            return;
        }

        RecognitionResult result = e.Result;
        string heard = result.Text.Trim().ToLowerInvariant();
        bool mayBeWakeWord = heard.Contains(wakeWord);
        if (result.Confidence < (mayBeWakeWord ? WorthCheckingConfidence : 0.6f))
        {
            return;
        }

        double roomSoundShare = result.Audio is { } audio && microphoneStream is not null
            ? microphoneStream.GetRoomSoundShare(audio.AudioPosition, audio.Duration)
            : 1;
        ClickyWindowsLogger.Log($"WindowsSpeechWakeWordService: heard '{heard}' (confidence {result.Confidence:0.00}, {roomSoundShare:0.00} from the room).");
        if (roomSoundShare < MinimumRoomSoundShare)
        {
            ClickyWindowsLogger.Log("WindowsSpeechWakeWordService: ignored, it came from the computer's own speakers.");
            return;
        }

        if (!mayBeWakeWord)
        {
            HandleUncheckedStopPhrase(result.Confidence, roomSoundShare);
            return;
        }

        try
        {
            await checkLock.WaitAsync();
            try
            {
                HeardPhrase phrase = await IdentifyAsync(result, roomSoundShare);
                // Something else may have started listening during the check.
                if (!isRunning || isPaused)
                {
                    return;
                }

                if (phrase == HeardPhrase.WakeWord)
                {
                    WakeWordDetected?.Invoke(this, EventArgs.Empty);
                }
                else if (phrase == HeardPhrase.Stop)
                {
                    StopPhraseDetected?.Invoke(this, EventArgs.Empty);
                }
            }
            finally
            {
                checkLock.Release();
            }
        }
        catch (Exception exception)
        {
            ClickyWindowsLogger.LogException("WindowsSpeechWakeWordService.HandleSpeechRecognized", exception);
        }
    }

    // "Stop listening" and "cancel that".
    private void HandleUncheckedStopPhrase(float confidence, double roomSoundShare)
    {
        // Clicky's own voice through the speakers has scored 0.86 for "cancel that", which cut its
        // answers off. No threshold separates that from the user, so while it talks the keyboard
        // shortcut is the way to interrupt. Song vocals have reached 0.78, and a lecture 0.88 with
        // 0.38 of the sound left.
        bool isClearEnough = !IsAssistantSpeaking && confidence >= 0.85f && roomSoundShare >= 0.5;
        if (!isClearEnough)
        {
            ClickyWindowsLogger.Log("WindowsSpeechWakeWordService: ignored an unclear stop phrase.");
            return;
        }

        StopPhraseDetected?.Invoke(this, EventArgs.Empty);
    }

    private enum HeardPhrase
    {
        Other,
        WakeWord,
        Stop
    }

    private async Task<HeardPhrase> IdentifyAsync(RecognitionResult result, double roomSoundShare)
    {
        bool isWakeWordAlone = result.Text.Trim().Equals(wakeWord, StringComparison.OrdinalIgnoreCase);
        if (isWakeWordAlone && result.Confidence >= ClearConfidence && roomSoundShare >= ClearRoomSoundShare)
        {
            return HeardPhrase.WakeWord;
        }

        string? transcript = verifier.IsAvailable && result.Audio is not null
            ? await verifier.TranscribeAsync(ToWaveFile(result.Audio))
            : null;
        HeardPhrase phrase = transcript is null
            ? isWakeWordAlone && result.Confidence >= UncheckedConfidence ? HeardPhrase.WakeWord : HeardPhrase.Other
            : !WakeWordVerifier.SoundsLikeWakeWord(transcript, wakeWord) ? HeardPhrase.Other
            : transcript.Contains("stop", StringComparison.OrdinalIgnoreCase) ? HeardPhrase.Stop
            : HeardPhrase.WakeWord;
        string shownTranscript = transcript is { Length: > 60 } ? transcript[..60] : transcript ?? "(no answer)";
        ClickyWindowsLogger.Log($"WindowsSpeechWakeWordService: checked, Whisper heard '{shownTranscript}', result: {phrase}.");
        return phrase;
    }

    // Whisper is unreliable when a word starts or ends right at the edge of the recording.
    private static byte[] ToWaveFile(RecognizedAudio audio)
    {
        using MemoryStream samples = new();
        audio.WriteToAudioStream(samples);
        WaveFormat format = new(audio.Format.SamplesPerSecond, audio.Format.BitsPerSample, audio.Format.ChannelCount);
        byte[] silence = new byte[(int)(format.SampleRate * SilenceAroundWakeWord.TotalSeconds) * format.BlockAlign];
        using MemoryStream waveFile = new();
        using (WaveFileWriter writer = new(waveFile, format))
        {
            writer.Write(silence, 0, silence.Length);
            writer.Write(samples.GetBuffer(), 0, (int)samples.Length);
            writer.Write(silence, 0, silence.Length);
        }

        return waveFile.ToArray();
    }

    private void HandleSpeechRejected(object? sender, SpeechRecognitionRejectedEventArgs e)
    {
        string? topGuess = e.Result?.Text;
        float topConfidence = e.Result?.Confidence ?? 0f;
        ClickyWindowsLogger.Log($"WindowsSpeechWakeWordService: speech rejected (best guess '{topGuess}', confidence {topConfidence:0.00}).");
    }

    public void Dispose()
    {
        _ = StopAsync(CancellationToken.None);
    }
}
