namespace Clicky.Windows.Models;

public sealed class FinalTranscriptResult
{
    public required string Text { get; init; }
    public string RawText { get; init; } = "";
    public double Confidence { get; init; }
    public IReadOnlyList<string> Alternatives { get; init; } = [];
}
