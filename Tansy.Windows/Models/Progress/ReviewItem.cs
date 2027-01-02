namespace Tansy.Windows.Models.Progress;

// One thing the user got stuck on or wants to revise, to be asked about again later.
public sealed record ReviewItem
{
    public required string Id { get; init; }
    public required string Topic { get; init; }
    public required string Question { get; init; }
    public required string Answer { get; init; }
    public required DateTime DueOn { get; init; }
    public DateTime AddedOn { get; init; } = DateTime.Today;
    public int CorrectCount { get; init; }
    public DateTime? OfferedOn { get; init; }
}
