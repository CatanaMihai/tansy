using System.Speech.AudioFormat;
using System.Speech.Recognition;
using Clicky.Windows.Contracts;
using Clicky.Windows.Infrastructure;
using Clicky.Windows.Services.Audio;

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

    // In a recorded lecture, words that sounded like "clicky" kept at most 0.23 of their loudness
    // after the speakers were removed. A person talking over it kept 0.30 to 1.
    private const double MinimumRoomSoundShare = 0.3;

    private SpeechRecognitionEngine? recognitionEngine;
    private EchoCancelledMicrophoneStream? microphoneStream;
    private bool isRunning;
    private bool isPaused;

    public event EventHandler? WakeWordDetected;
    public event EventHandler? StopPhraseDetected;

    public bool IsSupported { get; private set; } = true;
    public bool IsAssistantSpeaking { get; set; }

    public WindowsSpeechWakeWordService(string wakeWord)
    {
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

    private void HandleSpeechRecognized(object? sender, SpeechRecognizedEventArgs e)
    {
        if (e.Result is null || isPaused)
        {
            return;
        }

        // Saying "clicky" clearly scores above 0.9. Lower scores are mostly videos and music.
        if (e.Result.Confidence < 0.6f)
        {
            return;
        }

        string heard = e.Result.Text.Trim().ToLowerInvariant();
        double roomSoundShare = e.Result.Audio is { } audio && microphoneStream is not null
            ? microphoneStream.GetRoomSoundShare(audio.AudioPosition, audio.Duration)
            : 1;
        ClickyWindowsLogger.Log($"WindowsSpeechWakeWordService: heard '{heard}' (confidence {e.Result.Confidence:0.00}, {roomSoundShare:0.00} from the room).");
        if (roomSoundShare < MinimumRoomSoundShare)
        {
            ClickyWindowsLogger.Log("WindowsSpeechWakeWordService: ignored, it came from the computer's own speakers.");
            return;
        }

        if (stopPhrases.Any(stopPhrase => heard.Contains(stopPhrase)))
        {
            // Clicky's own voice through the speakers has scored 0.86 for "cancel that" and 0.84 for
            // "stop clicky", which cut its answers off. No threshold separates that from the user,
            // so while it talks the keyboard shortcut is the way to interrupt. Song vocals have
            // reached 0.78, and a clear "clicky stop" scores around 0.9.
            // A lecture has reached 0.88 with 0.38 of the sound left.
            bool isClearEnough = !IsAssistantSpeaking && e.Result.Confidence >= 0.85f && roomSoundShare >= 0.5;
            if (!isClearEnough)
            {
                ClickyWindowsLogger.Log("WindowsSpeechWakeWordService: ignored an unclear stop phrase.");
                return;
            }

            StopPhraseDetected?.Invoke(this, EventArgs.Empty);
            return;
        }

        if (heard.Contains(wakeWord))
        {
            WakeWordDetected?.Invoke(this, EventArgs.Empty);
        }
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
