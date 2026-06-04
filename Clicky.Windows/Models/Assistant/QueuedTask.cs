namespace Clicky.Windows.Models.Assistant;

public sealed class QueuedTask
{
    public required string Input { get; init; }
    public required string InputMode { get; init; } // "voice" | "typed"
    public required double Confidence { get; init; }
    public DateTimeOffset EnqueuedAt { get; init; } = DateTimeOffset.Now;
}
