using Tansy.Windows.Models.Assistant;
using Tansy.Windows.Models.Desktop;

namespace Tansy.Windows.Contracts;

public interface IPageStudySkill
{
    Task<ConnectorReadResult> HandleAsync(
        string normalizedTranscript,
        DesktopObservation observation,
        CancellationToken cancellationToken);
}
