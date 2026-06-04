using Clicky.Windows.Contracts;
using Clicky.Windows.Infrastructure;

namespace Clicky.Windows.Services.Audio;

public sealed class FallbackSpeechPlaybackClient : ISpeechPlaybackClient
{
    private readonly ISpeechPlaybackClient primaryClient;
    private readonly ISpeechPlaybackClient fallbackClient;

    public event EventHandler? PlaybackStarted;
    public event EventHandler? PlaybackCompleted;

    public FallbackSpeechPlaybackClient(ISpeechPlaybackClient initializedPrimaryClient, ISpeechPlaybackClient initializedFallbackClient)
    {
        primaryClient = initializedPrimaryClient;
        fallbackClient = initializedFallbackClient;

        primaryClient.PlaybackStarted += HandlePlaybackStarted;
        primaryClient.PlaybackCompleted += HandlePlaybackCompleted;
        fallbackClient.PlaybackStarted += HandlePlaybackStarted;
        fallbackClient.PlaybackCompleted += HandlePlaybackCompleted;
    }

    public async Task SpeakTextAsync(string text, CancellationToken cancellationToken)
    {
        try
        {
            await primaryClient.SpeakTextAsync(text, cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            ClickyWindowsLogger.LogException("FallbackSpeechPlaybackClient.PrimaryFailed", exception);
            await fallbackClient.SpeakTextAsync(text, cancellationToken);
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await primaryClient.StopAsync(cancellationToken);
        await fallbackClient.StopAsync(cancellationToken);
    }

    private void HandlePlaybackStarted(object? sender, EventArgs e) => PlaybackStarted?.Invoke(this, e);

    private void HandlePlaybackCompleted(object? sender, EventArgs e) => PlaybackCompleted?.Invoke(this, e);
}
