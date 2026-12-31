namespace Clicky.Windows.Configuration;

public sealed class LifeTrackerOptions
{
    public const string DefaultBaseUrl = "http://localhost:8001";

    public string BaseUrl { get; init; } = DefaultBaseUrl;

    public string LearningBaseUrl => $"{BaseUrl.TrimEnd('/')}/api/learning";
}
