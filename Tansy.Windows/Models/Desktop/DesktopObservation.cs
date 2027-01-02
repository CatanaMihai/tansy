using Tansy.Windows.Models;
using Tansy.Windows.Models.Memory;

namespace Tansy.Windows.Models.Desktop;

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
    public bool HasLightsConnected { get; init; }
    public IReadOnlyList<string> LightNames { get; init; } = [];
    // Empty when no television is connected.
    public string TvName { get; init; } = "";
    public IReadOnlyList<string> TvAppNames { get; init; } = [];
}
