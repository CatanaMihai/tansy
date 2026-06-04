using Clicky.Windows.Models.Desktop;
using Clicky.Windows.Models.Memory;

namespace Clicky.Windows.Contracts;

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
