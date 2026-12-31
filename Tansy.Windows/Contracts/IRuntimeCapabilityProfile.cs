using Tansy.Windows.Models.Assistant;

namespace Tansy.Windows.Contracts;

public interface IRuntimeCapabilityProfile
{
    RuntimeCapabilityProfile CurrentProfile { get; }
}
