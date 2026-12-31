namespace Tansy.Windows.Configuration;

// Hybrid interaction settings (plan §5): push-to-talk is always available; wake
// word is an optional layer on top.
public sealed class AssistantInteractionOptions
{
    public bool WakeWordEnabled { get; init; } = false;
    public string WakeWord { get; init; } = "tansy";
}
