namespace Clicky.Windows.Models;

public sealed class PermissionSnapshot
{
    public required bool HasMicrophoneAccess { get; init; }
    public required bool HasScreenCaptureAccess { get; init; }
    public required bool HasGlobalShortcutAccess { get; init; }
    public required string MicrophoneStatusText { get; init; }
    public required string ScreenCaptureStatusText { get; init; }
    public required string GlobalShortcutStatusText { get; init; }

    public bool IsReady => HasMicrophoneAccess && HasScreenCaptureAccess && HasGlobalShortcutAccess;
}
