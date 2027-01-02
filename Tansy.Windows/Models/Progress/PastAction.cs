using System.Text.Json.Serialization;
using Tansy.Windows.Models.Desktop;

namespace Tansy.Windows.Models.Progress;

// Something Tansy did on the computer, and how to put it back where that is possible.
public sealed record PastAction
{
    public required int Id { get; init; }
    public required string Description { get; init; }
    public DateTimeOffset When { get; init; } = DateTimeOffset.Now;
    public bool WasUndone { get; init; }

    // Windows are known by a number that changes when they close, so this is not kept between runs.
    [JsonIgnore]
    public DesktopAction? UndoAction { get; init; }

    [JsonIgnore]
    public bool CanUndo => UndoAction is not null && !WasUndone;

    [JsonIgnore]
    public string TimeLabel => When.LocalDateTime.Date == DateTime.Today
        ? When.LocalDateTime.ToString("t")
        : When.LocalDateTime.ToString("d MMM, t");
}
