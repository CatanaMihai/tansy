using Clicky.Windows.Models.Assistant;

namespace Clicky.Windows.Contracts;

public interface IRuntimeCapabilityProfile
{
    RuntimeCapabilityProfile CurrentProfile { get; }
}
