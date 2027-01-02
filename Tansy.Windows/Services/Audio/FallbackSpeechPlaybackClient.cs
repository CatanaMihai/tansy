using System.Threading.Channels;
using Tansy.Windows.Contracts;
using Tansy.Windows.Infrastructure;

namespace Tansy.Windows.Services.Audio;

public sealed class FallbackSpeechPlaybackClient : ISpeechPlaybackClient, IDisposable
{
    private readonly ISpeechPlaybackClient primaryClient;
    private readonly ISpeechPlaybackClient fallbackClient;

    public event EventHandler? PlaybackStarted;
    public event EventHandler? PlaybackCompleted;
    public event Action<int>? CharactersSpoken;

    public FallbackSpeechPlaybackClient(ISpeechPlaybackClient initializedPrimaryClient, ISpeechPlaybackClient initializedFallbackClient)
    {
        primaryClient = initializedPrimaryClient;
        fallbackClient = initializedFallbackClient;

        primaryClient.PlaybackStarted += HandlePlaybackStarted;
        primaryClient.PlaybackCompleted += HandlePlaybackCompleted;
        primaryClient.CharactersSpoken += count => CharactersSpoken?.Invoke(count);
        fallbackClient.CharactersSpoken += count => CharactersSpoken?.Invoke(count);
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
            TansyWindowsLogger.LogException("FallbackSpeechPlaybackClient.PrimaryFailed", exception);
            await fallbackClient.SpeakTextAsync(text, cancellationToken);
        }
    }

    public async Task SpeakSentencesAsync(IAsyncEnumerable<string> sentences, CancellationToken cancellationToken)
    {
        // Each voice gets its own copy, so the backup can say the whole answer.
        Channel<string> primarySentences = Channel.CreateUnbounded<string>();
        Channel<string> fallbackSentences = Channel.CreateUnbounded<string>();
        Task copyingTask = CopySentencesAsync();
        try
        {
            await primaryClient.SpeakSentencesAsync(primarySentences.Reader.ReadAllAsync(cancellationToken), cancellationToken);
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
        {
            TansyWindowsLogger.LogException("FallbackSpeechPlaybackClient.PrimaryFailed", exception);
            await fallbackClient.SpeakSentencesAsync(fallbackSentences.Reader.ReadAllAsync(cancellationToken), cancellationToken);
        }

        await copyingTask;

        async Task CopySentencesAsync()
        {
            try
            {
                await foreach (string sentence in sentences.WithCancellation(cancellationToken))
                {
                    primarySentences.Writer.TryWrite(sentence);
                    fallbackSentences.Writer.TryWrite(sentence);
                }
            }
            catch (OperationCanceledException)
            {
                // The voice that is speaking reports the cancellation.
            }
            finally
            {
                primarySentences.Writer.TryComplete();
                fallbackSentences.Writer.TryComplete();
            }
        }
    }

    public void Dispose()
    {
        (primaryClient as IDisposable)?.Dispose();
        (fallbackClient as IDisposable)?.Dispose();
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await primaryClient.StopAsync(cancellationToken);
        await fallbackClient.StopAsync(cancellationToken);
    }

    private void HandlePlaybackStarted(object? sender, EventArgs e) => PlaybackStarted?.Invoke(this, e);

    private void HandlePlaybackCompleted(object? sender, EventArgs e) => PlaybackCompleted?.Invoke(this, e);
}
