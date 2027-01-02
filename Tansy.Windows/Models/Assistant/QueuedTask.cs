namespace Tansy.Windows.Models.Assistant;

public sealed class QueuedTask
{
    public required string Input { get; init; }
    public required string InputMode { get; init; } // "voice" | "typed"
    public required double Confidence { get; init; }
    // Done once it has been answered or given up on.
    public TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public DateTimeOffset EnqueuedAt { get; init; } = DateTimeOffset.Now;
}
