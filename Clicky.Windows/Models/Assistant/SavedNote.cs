namespace Clicky.Windows.Models.Assistant;

public sealed class SavedNote
{
    public required string Title { get; init; }
    public required string Content { get; init; }
    public DateTimeOffset SavedAt { get; init; } = DateTimeOffset.Now;
    public string Id { get; init; } = Guid.NewGuid().ToString();
}
