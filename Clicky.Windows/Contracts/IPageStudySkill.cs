using Clicky.Windows.Models.Assistant;
using Clicky.Windows.Models.Desktop;

namespace Clicky.Windows.Contracts;

public interface IPageStudySkill
{
    Task<ConnectorReadResult> HandleAsync(
        string normalizedTranscript,
        DesktopObservation observation,
        CancellationToken cancellationToken);
}
