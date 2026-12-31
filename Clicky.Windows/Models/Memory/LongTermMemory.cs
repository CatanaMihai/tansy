namespace Clicky.Windows.Models.Memory;

public sealed class LongTermMemory
{
    public Dictionary<string, string> PreferredAppsByRole { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> AppAliases { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> RecentTargets { get; set; } = [];
    public List<string> RecentSites { get; set; } = [];
    public List<string> RecentTasks { get; set; } = [];
    public List<string> RememberedFacts { get; set; } = [];
    public string PreferredBrowser { get; set; } = "";
    public string PreferredMusicApp { get; set; } = "";
    public string PreferredMusicSource { get; set; } = "";
    public bool CalendarConnectorConfigured { get; set; }
    public bool EmailConnectorConfigured { get; set; }
}
