namespace Tansy.Windows.Models.Desktop;

public sealed class DesktopAction
{
    public required DesktopActionType ActionType { get; init; }
    public DesktopActionTarget? Target { get; init; }
    public string? Text { get; init; }
    public string? Url { get; init; }
    public string? Query { get; init; }
    public string[]? Keys { get; init; }
    public int? VolumePercent { get; init; }
    public int? VolumeDelta { get; init; }
    public bool? Mute { get; init; }
    public int? DisplayNumber { get; init; }
    public string? SuccessCheck { get; init; }
    public string? AppCommandName { get; init; }
    public string? WorkflowName { get; init; }
    public string[]? FallbackKeys { get; init; }
    // Which entry of the action history to undo.
    public int? HistoryId { get; init; }
    public LightChange? Light { get; init; }
    public TvCommand? Tv { get; init; }
    // Where code goes: the number of a line in the editor, and whether to write over that line.
    public int? LineNumber { get; init; }
    public bool ReplacesLine { get; init; }
    public int? CoordinateX { get; init; }
    public int? CoordinateY { get; init; }
    public int? CoordinateScreenNumber { get; init; }
}
