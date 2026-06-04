using Clicky.Windows.Models.Desktop;

namespace Clicky.Windows.Models.Assistant;

public sealed class IntentGateDecision
{
    public bool ShouldSkipAnthropic { get; init; }
    public string? LocalOnlyResponse { get; init; }
    public DesktopActionPlan LocalActionPlan { get; init; } = DesktopActionPlan.Empty;
    public string GatingSummary { get; init; } = "";
    public string TokenSavingSummary { get; init; } = "";
    public string ContextWindowMode { get; init; } = "";
    public string AppliedSkillName { get; init; } = "";
    public bool? ConnectorConfigured { get; init; }
}
