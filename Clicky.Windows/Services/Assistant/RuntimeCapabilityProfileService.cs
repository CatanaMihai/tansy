using Clicky.Windows.Contracts;
using Clicky.Windows.Models.Assistant;

namespace Clicky.Windows.Services.Assistant;

public sealed class RuntimeCapabilityProfileService : IRuntimeCapabilityProfile
{
    public RuntimeCapabilityProfile CurrentProfile { get; }

    public RuntimeCapabilityProfileService(string runtimeMode)
    {
        CurrentProfile = string.Equals(runtimeMode, "local", StringComparison.OrdinalIgnoreCase)
            ? new RuntimeCapabilityProfile
            {
                RuntimeMode = "local",
                SpeechAccuracyTier = "degraded",
                PlanningQualityTier = "degraded",
                VisionQualityTier = "limited",
                StructuredPlanningReliability = "medium",
                RepairStrategy = "conservative",
                SupportsStreaming = true,
                QualitySummary = "limited local reasoning path"
            }
            : new RuntimeCapabilityProfile
            {
                RuntimeMode = "cloud",
                SpeechAccuracyTier = "high",
                PlanningQualityTier = "high",
                VisionQualityTier = "high",
                StructuredPlanningReliability = "high",
                RepairStrategy = "aggressive",
                SupportsStreaming = true,
                QualitySummary = "high quality cloud assistant path"
            };
    }
}
