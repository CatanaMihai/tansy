using System.Speech.Recognition;
using Clicky.Windows.Contracts;
using Clicky.Windows.Infrastructure;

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

    private SpeechRecognitionEngine? recognitionEngine;
    private bool isRunning;
    private bool isPaused;

    public event EventHandler? WakeWordDetected;
    public event EventHandler? StopPhraseDetected;

    public bool IsSupported { get; private set; } = true;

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
            recognitionEngine.SetInputToDefaultAudioDevice();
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

    // Pause/Resume release and re-acquire the microphone so a full transcription
    // turn (which uses NAudio) does not contend with the SAPI recognizer.
    public void Pause()
    {
        if (!isRunning || isPaused || recognitionEngine is null)
        {
            return;
        }

        try
        {
            recognitionEngine.RecognizeAsyncCancel();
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
            recognitionEngine.RecognizeAsync(RecognizeMode.Multiple);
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
        if (e.Result is null)
        {
            return;
        }

        // SAPI confidence is conservative for invented words like "clicky";
        // keep the threshold low and rely on the tiny fixed grammar for accuracy.
        if (e.Result.Confidence < 0.35f)
        {
            return;
        }

        string heard = e.Result.Text.Trim().ToLowerInvariant();
        ClickyWindowsLogger.Log($"WindowsSpeechWakeWordService: heard '{heard}' (confidence {e.Result.Confidence:0.00}).");

        if (stopPhrases.Any(stopPhrase => heard.Contains(stopPhrase)))
        {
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
