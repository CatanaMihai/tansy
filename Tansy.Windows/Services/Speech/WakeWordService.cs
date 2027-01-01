using System.Diagnostics;
using Tansy.Windows.Configuration;
using Tansy.Windows.Contracts;
using Tansy.Windows.Infrastructure;
using Tansy.Windows.Models;

namespace Tansy.Windows.Services.Speech;

// Runs the wake word detectors and has Whisper confirm whatever they notice. They miss different
// calls: openWakeWord hears "hey Jarvis" even in loud music, and the recognizer built into Windows
// is better at a quick "Jarvis, pause the music".
public sealed class WakeWordService : IWakeWordService, IDisposable
{
    // Below this, nearly all of the sound came from the computer's own speakers.
    private const double MinimumRoomSoundShare = 0.15;

    private readonly string wakeWord;
    private readonly IMicrophone microphone;
    private readonly WakeWordVerifier verifier;
    private readonly IReadOnlyList<WakeWordDetector> detectors;
    private readonly SemaphoreSlim checkLock = new(1, 1);
    private long firstPosition;
    private volatile bool isPaused;
    private volatile bool isRunning;

    public event EventHandler<WakeCall>? WakeWordDetected;

    public WakeWordService(string initializedWakeWord, IMicrophone initializedMicrophone, LocalRuntimeOptions options)
    {
        wakeWord = initializedWakeWord;
        microphone = initializedMicrophone;
        verifier = new WakeWordVerifier(options);
        bool hasModel = OpenWakeWordModel.IsInstalled(options.WakeWordModelFolderPath, wakeWord);
        WindowsSpeechWakeWordDetector windowsDetector = new(wakeWord, microphone, isBackup: hasModel, canBeChecked: verifier.IsAvailable);
        detectors = hasModel
            ? [new OpenWakeWordDetector(wakeWord, options.WakeWordModelFolderPath, microphone), windowsDetector]
            : [windowsDetector];
    }

    public bool IsSupported { get; private set; } = true;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            verifier.Prepare();
            microphone.Open();
        }
        catch (Exception exception)
        {
            IsSupported = false;
            TansyWindowsLogger.LogException("WakeWordService: no microphone", exception);
            return Task.CompletedTask;
        }

        isPaused = false;
        isRunning = true;
        int startedCount = 0;
        foreach (WakeWordDetector detector in detectors)
        {
            try
            {
                detector.Start();
                detector.CandidateNoticed += HandleCandidate;
                startedCount += 1;
                TansyWindowsLogger.Log($"WakeWordService: {detector.GetType().Name} is listening for '{wakeWord}'.");
            }
            catch (Exception exception)
            {
                // The other detector may still work.
                TansyWindowsLogger.LogException($"WakeWordService: {detector.GetType().Name}", exception);
            }
        }

        IsSupported = startedCount > 0;
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        if (isRunning)
        {
            isRunning = false;
            foreach (WakeWordDetector detector in detectors)
            {
                detector.CandidateNoticed -= HandleCandidate;
                detector.Stop();
            }

            microphone.Close();
        }

        return Task.CompletedTask;
    }

    public void Pause() => isPaused = true;

    public void Resume()
    {
        if (isPaused)
        {
            // The Windows recognizer can report a sound a while after it was made.
            Interlocked.Exchange(ref firstPosition, microphone.Position);
            isPaused = false;
        }
    }

    private async void HandleCandidate(WakeWordDetector detector, WakeCandidate candidate)
    {
        if (isPaused || candidate.Call.Start < Interlocked.Read(ref firstPosition))
        {
            return;
        }

        try
        {
            short[] audio = microphone.GetAudio(candidate.Call.Start, microphone.Position);
            await checkLock.WaitAsync();
            try
            {
                double roomSoundShare = microphone.GetRoomSoundShare(candidate.Call.Start, candidate.Call.End);
                if (isPaused || !isRunning || roomSoundShare < MinimumRoomSoundShare)
                {
                    return;
                }

                Stopwatch stopwatch = Stopwatch.StartNew();
                string? transcript = verifier.IsAvailable
                    ? await verifier.TranscribeAsync(audio, wakeWord)
                    : null;
                bool wasCalled = transcript is null
                    ? candidate.IsCertain
                    : WakeWordVerifier.SoundsLikeWakeWord(transcript, wakeWord);
                // Whisper sometimes hears the name in other speech because it was told to expect it. The
                // trained model rarely agrees by mistake, so only the Windows recognizer needs this.
                if (wasCalled && transcript is not null && detectors.Count > 1 && detector is WindowsSpeechWakeWordDetector)
                {
                    wasCalled = await verifier.HearsNameWithoutHintAsync(audio, wakeWord);
                }

                // Other people's conversations stay out of the log.
                TansyWindowsLogger.Log(
                    $"{detector.GetType().Name}: noticed something ({candidate.Confidence:0.00}, {roomSoundShare:0.00} from the room), "
                    + $"checked in {stopwatch.ElapsedMilliseconds} ms: {(wasCalled ? $"called, '{transcript ?? "(could not check)"}'" : transcript is null ? "could not check, so ignored" : "not the wake word")}.");

                // Something else may have started listening during the check.
                if (wasCalled && !isPaused && isRunning)
                {
                    WakeWordDetected?.Invoke(this, candidate.Call);
                }
            }
            finally
            {
                checkLock.Release();
            }
        }
        catch (Exception exception)
        {
            TansyWindowsLogger.LogException("WakeWordService.HandleCandidate", exception);
        }
    }

    public void Dispose()
    {
        _ = StopAsync(CancellationToken.None);
        verifier.Dispose();
    }
}
