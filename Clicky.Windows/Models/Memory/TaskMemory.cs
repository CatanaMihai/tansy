namespace Clicky.Windows.Models.Memory;

public sealed class TaskMemory
{
    public string CurrentGoal { get; set; } = "";
    public string ActiveAppName { get; set; } = "";
    public string ActiveWindowTitle { get; set; } = "";
    public string ActiveDocumentTitle { get; set; } = "";
    public string TargetWebsite { get; set; } = "";
    public string TargetMediaItem { get; set; } = "";
    public string PendingNextStep { get; set; } = "";
    public string LastSuccessfulTarget { get; set; } = "";
    public string LastFailedTarget { get; set; } = "";
    public string LastSpokenText { get; set; } = "";
    public string LastActionSummary { get; set; } = "";
}
