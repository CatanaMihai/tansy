using Tansy.Windows.Infrastructure;
using Tansy.Windows.Models.Progress;

namespace Tansy.Windows.Services.Progress;

// Where the user and Tansy left off. Saved after every step, so that it survives a restart.
public sealed class UnfinishedTaskList
{
    private const int MaximumTaskCount = 8;
    private static readonly TimeSpan LongestTimeKept = TimeSpan.FromDays(30);

    private readonly JsonListFile<UnfinishedTask> file;
    private readonly object tasksLock = new();
    private List<UnfinishedTask> tasks;

    public UnfinishedTaskList(string directoryPath)
    {
        file = new JsonListFile<UnfinishedTask>(directoryPath, "unfinished-tasks.json");
        tasks = file.Load().Where(task => DateTimeOffset.Now - task.UpdatedAt < LongestTimeKept).ToList();
    }

    public void Save(UnfinishedTask task) => Change(current => current.Where(other => !HasTitle(other, task.Title)).Append(task).TakeLast(MaximumTaskCount).ToList());

    public void Finish(string title)
    {
        lock (tasksLock)
        {
            if (!tasks.Any(task => HasTitle(task, title)))
            {
                return;
            }
        }
        Change(current => current.Where(task => !HasTitle(task, title)).ToList());
    }

    public void Clear() => Change(_ => []);

    public string Describe()
    {
        lock (tasksLock)
        {
            return string.Join(Environment.NewLine, tasks.Select(task =>
                $"- \"{task.Title}\" ({task.UpdatedAt.LocalDateTime:dddd d MMMM, HH:mm}). Done: {task.Done} Next: {task.Next}"));
        }
    }

    private static bool HasTitle(UnfinishedTask task, string title) => string.Equals(task.Title.Trim(), title.Trim(), StringComparison.OrdinalIgnoreCase);

    private void Change(Func<List<UnfinishedTask>, List<UnfinishedTask>> change)
    {
        lock (tasksLock)
        {
            tasks = change(tasks);
            file.Save(tasks);
        }
    }
}
