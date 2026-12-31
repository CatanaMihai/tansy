using System.Speech.Synthesis;
using Clicky.Windows.Configuration;
using Clicky.Windows.Contracts;
using Clicky.Windows.Infrastructure;

namespace Clicky.Windows.Services.Audio;

public sealed class WindowsSpeechPlaybackClient : ISpeechPlaybackClient
{
    private readonly LocalRuntimeOptions localRuntimeOptions;
    private readonly SpeechSynthesizer speechSynthesizer = new();

    public event EventHandler? PlaybackStarted;
    public event EventHandler? PlaybackCompleted;

    public WindowsSpeechPlaybackClient(LocalRuntimeOptions initializedLocalRuntimeOptions)
    {
        localRuntimeOptions = initializedLocalRuntimeOptions;
        // Windows voices take a speed from -10 to 10, where 0 is normal.
        speechSynthesizer.Rate = Math.Clamp((int)Math.Round((localRuntimeOptions.VoiceSpeed - 1) * 10), -10, 10);

        if (!string.IsNullOrWhiteSpace(localRuntimeOptions.LocalTtsVoiceName))
        {
            try
            {
                speechSynthesizer.SelectVoice(localRuntimeOptions.LocalTtsVoiceName);
            }
            catch
            {
            }
        }
    }

    public Task SpeakTextAsync(string text, CancellationToken cancellationToken)
    {
        ClickyWindowsLogger.Log($"WindowsSpeechPlaybackClient: speaking text length={text.Length}.");
        TaskCompletionSource playbackCompletionSource = new(TaskCreationOptions.RunContinuationsAsynchronously);

        EventHandler<SpeakCompletedEventArgs>? completionHandler = null;
        completionHandler = (_, _) =>
        {
            speechSynthesizer.SpeakCompleted -= completionHandler;
            PlaybackCompleted?.Invoke(this, EventArgs.Empty);
            playbackCompletionSource.TrySetResult();
        };

        speechSynthesizer.SpeakCompleted += completionHandler;
        PlaybackStarted?.Invoke(this, EventArgs.Empty);
        speechSynthesizer.SpeakAsync(text);

        cancellationToken.Register(() =>
        {
            speechSynthesizer.SpeakAsyncCancelAll();
            playbackCompletionSource.TrySetCanceled(cancellationToken);
        });

        return playbackCompletionSource.Task;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        ClickyWindowsLogger.Log("WindowsSpeechPlaybackClient: stop requested.");
        speechSynthesizer.SpeakAsyncCancelAll();
        return Task.CompletedTask;
    }
}
