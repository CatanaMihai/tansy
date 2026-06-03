namespace Clicky.Windows.Configuration;

// Hybrid interaction settings (plan §5): push-to-talk is always available; wake
// word and continuous post-wake conversation are optional layers on top.
public sealed class AssistantInteractionOptions
{
    public bool WakeWordEnabled { get; init; } = false;
    public string WakeWord { get; init; } = "clicky";
    public bool ContinuousConversationEnabled { get; init; } = true;
    public int ContinuousTimeoutSeconds { get; init; } = 8;
}
