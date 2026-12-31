using System.Text.RegularExpressions;
using System.Threading.Channels;
using Clicky.Windows.Contracts;

namespace Clicky.Windows.Core;

// Speaks an answer sentence by sentence while the rest of it is still being written.
internal sealed class StreamingSpeech(Func<IAsyncEnumerable<string>, Task> speakSentences)
{
    // A full stop only ends a sentence when a space follows, which keeps "0.95" together.
    private static readonly Regex SentenceEndPattern = new(@"[.!?]+[""')\]]*\s+", RegexOptions.Compiled);

    private readonly Channel<string> sentences = Channel.CreateUnbounded<string>();
    private Task? speakingTask;
    private int spokenLength;

    public bool HasStarted => speakingTask is not null;

    public void Update(string textSoFar)
    {
        while (spokenLength < textSoFar.Length)
        {
            Match sentenceEnd = SentenceEndPattern.Match(textSoFar, spokenLength);
            if (!sentenceEnd.Success)
            {
                return;
            }

            int sentenceEndIndex = sentenceEnd.Index + sentenceEnd.Length;
            Say(textSoFar[spokenLength..sentenceEndIndex]);
            spokenLength = sentenceEndIndex;
        }
    }

    public async Task FinishAsync(string completeText)
    {
        if (spokenLength < completeText.Length)
        {
            Say(completeText[spokenLength..]);
        }

        sentences.Writer.TryComplete();
        if (speakingTask is not null)
        {
            await speakingTask;
        }
    }

    // Something to say while the answer is still being looked up.
    public void SayWhileWaiting(string sentence)
    {
        if (!HasStarted)
        {
            Say(sentence);
        }
    }

    // Ends playback cleanly when the turn fails partway through.
    public void Abandon() => sentences.Writer.TryComplete();

    private void Say(string sentence)
    {
        sentences.Writer.TryWrite(sentence.Trim());
        speakingTask ??= speakSentences(sentences.Reader.ReadAllAsync());
    }
}
