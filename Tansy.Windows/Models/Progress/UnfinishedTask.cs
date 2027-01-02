namespace Tansy.Windows.Models.Progress;

// Something the user and Tansy were in the middle of.
public sealed record UnfinishedTask
{
    public required string Title { get; init; }
    public string Done { get; init; } = "";
    public string Next { get; init; } = "";
    public DateTimeOffset UpdatedAt { get; init; } = DateTimeOffset.Now;
}
