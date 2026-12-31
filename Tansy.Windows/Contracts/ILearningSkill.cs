using Tansy.Windows.Models.Assistant;

namespace Tansy.Windows.Contracts;

public interface ILearningSkill
{
    Task<ConnectorReadResult> HandleAsync(string normalizedTranscript, CancellationToken cancellationToken);
}
