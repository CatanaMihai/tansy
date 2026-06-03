namespace Clicky.Windows.Models;

public sealed class PointInstruction
{
    public required string SpokenText { get; init; }
    public required string? ElementLabel { get; init; }
    public required int? ScreenNumber { get; init; }
    public required double? PixelX { get; init; }
    public required double? PixelY { get; init; }

    public bool HasCoordinate => PixelX.HasValue && PixelY.HasValue;
}
