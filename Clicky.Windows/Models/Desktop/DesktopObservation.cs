using Clicky.Windows.Models;
using Clicky.Windows.Models.Memory;

namespace Clicky.Windows.Models.Desktop;

public sealed class DesktopObservation
{
    public required IReadOnlyList<WindowInfo> OpenWindows { get; init; }
    public WindowInfo? ForegroundWindow { get; init; }
    public required IReadOnlyList<InstalledApp> InstalledAppMatches { get; init; }
    public required IReadOnlyList<MediaSessionInfo> ActiveMediaSessions { get; init; }
    public required SystemVolumeInfo SystemVolume { get; init; }
    public required IReadOnlyList<BrowserInfo> BrowserCandidates { get; init; }
    public required IReadOnlyList<CompanionScreenCapture> ScreenCaptures { get; init; }
    public TaskMemory? TaskMemory { get; init; }
    public string PreviousExecutionSummary { get; init; } = "";
    public int DisplayCount { get; init; }
    public WindowUiSummary? ActiveWindowUiSummary { get; init; }
    public WindowUiSummary? TargetWindowUiSummary { get; init; }
    public IReadOnlyList<string> KnownWorkflowStates { get; init; } = [];
    public BrowserPageSnapshot? BrowserPage { get; init; }
    public ReadingContext? Reading { get; init; }
    public IReadOnlyList<string> InstalledMusicApps { get; init; } = [];
}
