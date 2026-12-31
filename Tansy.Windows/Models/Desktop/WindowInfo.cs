namespace Tansy.Windows.Models.Desktop;

public sealed class WindowInfo
{
    public required IntPtr Handle { get; init; }
    public required string Title { get; init; }
    public required string ProcessName { get; init; }
    // The name people use, such as "Microsoft Edge" where the process is called "msedge".
    public string AppName { get; init; } = "";
    public required string ExecutablePath { get; init; }
    public required int ProcessId { get; init; }
    public required bool IsMinimized { get; init; }
    public required bool IsMaximized { get; init; }
    public required int Left { get; init; }
    public required int Top { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
}
