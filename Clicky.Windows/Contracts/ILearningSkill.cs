using Clicky.Windows.Models.Assistant;

namespace Clicky.Windows.Contracts;

public interface ILearningSkill
{
    Task<ConnectorReadResult> HandleAsync(string normalizedTranscript, CancellationToken cancellationToken);
}
