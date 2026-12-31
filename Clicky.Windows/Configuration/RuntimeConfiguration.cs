namespace Clicky.Windows.Configuration;

public sealed class RuntimeConfiguration
{
    public required string RuntimeMode { get; init; }
    public required WorkerProxyOptions WorkerProxyOptions { get; init; }
    public required LocalRuntimeOptions LocalRuntimeOptions { get; init; }
    public SubscriptionOptions SubscriptionOptions { get; init; } = new();
    public LifeTrackerOptions LifeTrackerOptions { get; init; } = new();
    public AssistantInteractionOptions InteractionOptions { get; init; } = new();
}
