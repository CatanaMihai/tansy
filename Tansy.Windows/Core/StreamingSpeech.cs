using System.Text.RegularExpressions;
using System.Threading.Channels;
using Tansy.Windows.Contracts;

namespace Tansy.Windows.Core;

// Speaks an answer sentence by sentence while the rest of it is still being written.
internal sealed class StreamingSpeech(Func<IAsyncEnumerable<string>, Task> speakSentences)
{
    // A full stop only ends a sentence when a space follows, which keeps "0.95" together.
    private static readonly Regex SentenceEndPattern = new(@"[.!?]+[""')\]]*\s+", RegexOptions.Compiled);

    private Channel<string> sentences = Channel.CreateUnbounded<string>();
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

    // The last sentence has no space after it, and would otherwise wait for the end of the reply.
    public void SayRest(string completeText)
    {
        Update(completeText);
        if (spokenLength < completeText.Length)
        {
            Say(completeText[spokenLength..]);
            spokenLength = completeText.Length;
        }
    }

    public async Task FinishAsync(string completeText)
    {
        SayRest(completeText);

        sentences.Writer.TryComplete();
        if (speakingTask is not null)
        {
            await speakingTask;
        }
    }

    // Finishes what is being said, so that something else can speak. The voice can only do one
    // thing at a time and stays taken while more sentences may come.
    public async Task PauseAsync()
    {
        if (speakingTask is null)
        {
            return;
        }

        sentences.Writer.TryComplete();
        await speakingTask;
        sentences = Channel.CreateUnbounded<string>();
        speakingTask = null;
    }

    // Something to say while the answer is still being looked up.
    public void SayWhileWaiting(string sentence)
    {
        if (!HasStarted)
        {
            Say(sentence);
        }
    }

    // Something to say before the answer, even when something else was said already.
    public void SayBeforeAnswer(string sentence) => Say(sentence);

    // Ends playback cleanly when the turn fails partway through.
    public void Abandon() => sentences.Writer.TryComplete();

    private void Say(string sentence)
    {
        sentences.Writer.TryWrite(sentence.Trim());
        speakingTask ??= speakSentences(sentences.Reader.ReadAllAsync());
    }
}
