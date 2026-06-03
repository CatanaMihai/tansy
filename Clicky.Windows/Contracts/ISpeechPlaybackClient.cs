namespace Clicky.Windows.Contracts;

public interface ISpeechPlaybackClient
{
    event EventHandler? PlaybackStarted;
    event EventHandler? PlaybackCompleted;

    Task SpeakTextAsync(string text, CancellationToken cancellationToken);
    Task StopAsync(CancellationToken cancellationToken);
}
