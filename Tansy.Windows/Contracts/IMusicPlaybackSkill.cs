using Tansy.Windows.Models.Desktop;
using Tansy.Windows.Models.Memory;

namespace Tansy.Windows.Contracts;

public interface IMusicPlaybackSkill
{
    bool TryBuildPlan(
        string normalizedTranscript,
        DesktopObservation observation,
        LongTermMemory longTermMemory,
        out DesktopActionPlan desktopActionPlan,
        out string spokenResponse,
        out string skillSummary);
}
