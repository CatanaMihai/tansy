using Tansy.Windows.Infrastructure;
using Tansy.Windows.Models.Desktop;
using Tansy.Windows.Models.Progress;

namespace Tansy.Windows.Services.Progress;

// Everything Tansy has done on the computer, newest last, so that it can be looked at and undone.
public sealed class ActionHistory
{
    private const int MaximumActionCount = 300;
    private const int MaximumDescribedActions = 10;
    private static readonly TimeSpan RecentTime = TimeSpan.FromHours(12);

    private readonly JsonListFile<PastAction> file;
    private readonly object actionsLock = new();
    private List<PastAction> actions;

    public event Action? Changed;

    public ActionHistory(string directoryPath)
    {
        file = new JsonListFile<PastAction>(directoryPath, "action-history.json");
        actions = file.Load();
    }

    public IReadOnlyList<PastAction> Actions
    {
        get
        {
            lock (actionsLock)
            {
                return actions.ToList();
            }
        }
    }

    // The observation is from before the action, which is what undoing it goes back to.
    public void Record(DesktopAction action, DesktopObservation observationBefore)
    {
        if (ActionReversal.Describe(action, observationBefore) is not { } description)
        {
            return;
        }

        Change(current => current.Append(new PastAction
        {
            Id = (current.LastOrDefault()?.Id ?? 0) + 1,
            Description = description,
            UndoAction = ActionReversal.Reverse(action, observationBefore)
        }).TakeLast(MaximumActionCount).ToList());
    }

    public PastAction? Find(int id) => Actions.FirstOrDefault(action => action.Id == id);

    public void MarkUndone(int id) =>
        Change(current => current.Select(action => action.Id == id ? action with { WasUndone = true } : action).ToList());

    public void Clear() => Change(_ => []);

    public string Describe() => string.Join(Environment.NewLine, Actions
        .Where(action => DateTimeOffset.Now - action.When < RecentTime)
        .TakeLast(MaximumDescribedActions)
        .Select(action => $"- {action.Id}: {action.When.LocalDateTime:HH:mm} {action.Description}{(action.WasUndone ? " (undone)" : action.CanUndo ? " (undo_action works)" : "")}"));

    private void Change(Func<List<PastAction>, List<PastAction>> change)
    {
        lock (actionsLock)
        {
            actions = change(actions);
            file.Save(actions);
        }
        Changed?.Invoke();
    }
}
