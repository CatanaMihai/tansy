using System.Text.Json.Serialization;
using Clicky.Windows.Services.Notes;

namespace Clicky.Windows.Models.Assistant;

public sealed class SavedNote
{
    private string? plainText;

    public required string Title { get; init; }
    public required string Content { get; init; }
    public DateTimeOffset SavedAt { get; init; } = DateTimeOffset.Now;
    public string Id { get; init; } = Guid.NewGuid().ToString();

    [JsonIgnore]
    public string PlainText => plainText ??= NoteMarkup.ToPlainText(Content);

    [JsonIgnore]
    public string Preview
    {
        get
        {
            string text = string.Join(' ', PlainText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            return text.Length > 120 ? text[..120] : text;
        }
    }

    [JsonIgnore]
    public string DayGroup => (DateTime.Today - SavedAt.LocalDateTime.Date).Days switch
    {
        <= 0 => "Today",
        1 => "Yesterday",
        < 7 => "Previous 7 days",
        < 30 => "Previous 30 days",
        _ => SavedAt.LocalDateTime.ToString("MMMM yyyy")
    };

    [JsonIgnore]
    public string ShortTime => DayGroup is "Today" or "Yesterday"
        ? SavedAt.LocalDateTime.ToString("t")
        : SavedAt.LocalDateTime.ToString("d MMM");

    [JsonIgnore]
    public string LongTime => $"{SavedAt.LocalDateTime:d MMMM yyyy}, {SavedAt.LocalDateTime:t}";
}
