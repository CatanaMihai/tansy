namespace Clicky.Windows.Models;

public sealed class CompanionScreenCapture
{
    public required byte[] ImageData { get; init; }
    public required string Label { get; init; }
    public required string ScreenId { get; init; }
    public required string DeviceName { get; init; }
    public required bool IsPrimary { get; init; }
    public required bool IsCursorScreen { get; init; }
    public required int PlannerPixelWidth { get; init; }
    public required int PlannerPixelHeight { get; init; }
    public required int PixelWidth { get; init; }
    public required int PixelHeight { get; init; }
    public required int LogicalWidth { get; init; }
    public required int LogicalHeight { get; init; }
    public required uint DpiX { get; init; }
    public required uint DpiY { get; init; }
    public required double VirtualLeft { get; init; }
    public required double VirtualTop { get; init; }
    public required double ScaleFactor { get; init; }
}
