using System.Globalization;

namespace Tansy.Windows.Services.Audio;

// Works out which words are being heard from how much audio has been played.
internal sealed class SpokenTextTracker(int bytesPerSecond)
{
    private const string ReportStart = "line-end ";
    // Until a voice reports how long a sentence is, or when it never does.
    private const double TypicalCharactersPerSecond = 15;

    private readonly object stateLock = new();
    private readonly List<int> sentenceLengths = [];
    private readonly List<long> sentenceEnds = [];

    public void AddSentence(int length)
    {
        lock (stateLock)
        {
            sentenceLengths.Add(length);
        }
    }

    // True when the line says where in the audio a sentence ends.
    public bool ReadReport(string line)
    {
        if (!line.StartsWith(ReportStart, StringComparison.Ordinal) || !long.TryParse(line[ReportStart.Length..], NumberStyles.Integer, CultureInfo.InvariantCulture, out long end))
        {
            return false;
        }
        lock (stateLock)
        {
            sentenceEnds.Add(end);
        }
        return true;
    }

    public int CountCharacters(long playedByteCount)
    {
        lock (stateLock)
        {
            int charactersBefore = 0;
            long start = 0;
            for (int index = 0; index < sentenceLengths.Count; index += 1)
            {
                int length = sentenceLengths[index];
                long end = index < sentenceEnds.Count
                    ? sentenceEnds[index]
                    : start + Math.Max((long)(length / TypicalCharactersPerSecond * bytesPerSecond), 1);
                if (playedByteCount < end)
                {
                    return charactersBefore + (int)(length * Math.Max(playedByteCount - start, 0) / Math.Max(end - start, 1));
                }
                start = end;
                // One more for the space between sentences.
                charactersBefore += length + 1;
            }
            return Math.Max(charactersBefore - 1, 0);
        }
    }
}
