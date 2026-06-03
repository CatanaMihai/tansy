namespace Clicky.Windows.Models.Desktop;

public sealed class WindowInfo
{
    public required IntPtr Handle { get; init; }
    public required string Title { get; init; }
    public required string ProcessName { get; init; }
    public required string ExecutablePath { get; init; }
    public required int ProcessId { get; init; }
    public required bool IsMinimized { get; init; }
    public required bool IsMaximized { get; init; }
    public required int Left { get; init; }
    public required int Top { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
}
