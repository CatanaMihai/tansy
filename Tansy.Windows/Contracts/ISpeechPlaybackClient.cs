namespace Tansy.Windows.Contracts;

public interface ISpeechPlaybackClient
{
    event EventHandler? PlaybackStarted;
    event EventHandler? PlaybackCompleted;
    // How many characters of the current text have been said so far, with one space between
    // sentences. Voices that cannot tell never raise it.
    event Action<int>? CharactersSpoken { add { } remove { } }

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
