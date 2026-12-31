namespace Clicky.Windows.Contracts;

public interface ISpeechPlaybackClient
{
    event EventHandler? PlaybackStarted;
    event EventHandler? PlaybackCompleted;

    Task SpeakTextAsync(string text, CancellationToken cancellationToken);
    // Speaks sentences while later ones are still being written. Voices that cannot do that
    // wait for the complete text.
    async Task SpeakSentencesAsync(IAsyncEnumerable<string> sentences, CancellationToken cancellationToken)
    {
        List<string> completeText = [];
        await foreach (string sentence in sentences.WithCancellation(cancellationToken))
        {
            completeText.Add(sentence);
        }

        await SpeakTextAsync(string.Join(" ", completeText), cancellationToken);
    }

    Task StopAsync(CancellationToken cancellationToken);
}
