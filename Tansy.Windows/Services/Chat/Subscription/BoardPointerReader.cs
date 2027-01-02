using System.Text;
using Tansy.Windows.Models.Board;

namespace Tansy.Windows.Services.Chat.Subscription;

// Takes marks such as {a3} or {p1 3,106} out of what Tansy says. They tell its cursor where to go
// on the board, and must never be read out or shown.
internal static class BoardPointerReader
{
    public static string TakeOut(string markedText, out IReadOnlyList<BoardPointer> pointers)
    {
        StringBuilder text = new();
        List<BoardPointer> found = [];
        for (int index = 0; index < markedText.Length; index += 1)
        {
            char character = markedText[index];
            if (character == '{')
            {
                int end = markedText.IndexOf('}', index);
                if (end < 0)
                {
                    // The rest of the mark has not arrived yet.
                    break;
                }
                string[] parts = markedText[(index + 1)..end].Trim().Split(' ', 2, StringSplitOptions.TrimEntries);
                if (parts[0].Length > 0)
                {
                    found.Add(new BoardPointer(text.Length, parts[0], parts.Length > 1 ? parts[1] : ""));
                }
                index = end;
            }
            // One space between words, so that positions still match after splitting into sentences.
            else if (!char.IsWhiteSpace(character))
            {
                text.Append(character);
            }
            else if (text.Length > 0 && text[^1] != ' ')
            {
                text.Append(' ');
            }
        }
        pointers = found;
        return text.ToString();
    }
}
