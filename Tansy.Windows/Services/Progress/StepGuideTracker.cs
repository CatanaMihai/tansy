using Tansy.Windows.Models.Progress;

namespace Tansy.Windows.Services.Progress;

// The guide the user is being taken through, and how far they are. It is also kept as an
// unfinished task, so that "carry on" works after closing it or restarting.
public sealed class StepGuideTracker(UnfinishedTaskList unfinishedTasks)
{
    private readonly object guideLock = new();
    private StepGuide? current;

    public event Action? Changed;

    public StepGuide? Current
    {
        get
        {
            lock (guideLock)
            {
                return current;
            }
        }
    }

    public void Apply(StepGuideChange change)
    {
        StepGuide? guide = Current;
        if (change.IsFinished)
        {
            if (guide is not null)
            {
                unfinishedTasks.Finish(guide.Title);
                Show(null);
            }
            return;
        }

        if (change.Steps.Count > 0)
        {
            string title = change.Title.Length > 0 ? change.Title : guide?.Title ?? "Step by step";
            bool isSameGuide = guide is not null && string.Equals(guide.Title, title, StringComparison.OrdinalIgnoreCase);
            guide = new StepGuide(title, change.Steps, change.Step ?? (isSameGuide ? guide!.CurrentStep : 1), TansyWrites: isSameGuide && guide!.TansyWrites);
        }
        else if (guide is null)
        {
            return;
        }
        else
        {
            guide = guide with { CurrentStep = change.Step ?? guide.CurrentStep };
        }

        int step = Math.Clamp(guide.CurrentStep, 1, guide.Steps.Count);
        // The code of one step would be wrong beside the next.
        string earlierCode = Current is { } earlier && earlier.CurrentStep == step && earlier.Title == guide.Title ? earlier.Code : "";
        guide = guide with { CurrentStep = step, Code = change.Code ?? earlierCode, TansyWrites = change.TansyWrites ?? guide.TansyWrites };
        unfinishedTasks.Save(new UnfinishedTask
        {
            Title = guide.Title,
            Done = string.Join("; ", guide.Steps.Take(guide.CurrentStep - 1)),
            Next = $"Step {guide.CurrentStep} of {guide.Steps.Count}: {string.Join("; then ", guide.Steps.Skip(guide.CurrentStep - 1))}"
        });
        Show(guide);
    }

    // Puts it away without finishing it.
    public void Close() => Show(null);

    public string Describe()
    {
        if (Current is not { } guide)
        {
            return "";
        }

        IEnumerable<string> steps = guide.Steps.Select((step, index) =>
            $"{index + 1}. {step}{(index + 1 < guide.CurrentStep ? " (done)" : index + 1 == guide.CurrentStep ? " (they are on this one)" : "")}");
        string whoWrites = guide.TansyWrites
            ? "They asked you to write the code for this guide. When you move to a step that adds code, write it with write_code in that same reply."
            : "They do the steps themselves. Guide them, and write nothing for them unless they ask you to now.";
        return $"\"{guide.Title}\"{Environment.NewLine}{string.Join(Environment.NewLine, steps)}{(guide.Code.Length > 0 ? $"{Environment.NewLine}Code shown for this step:{Environment.NewLine}{guide.Code}" : "")}{Environment.NewLine}{whoWrites}";
    }

    private void Show(StepGuide? guide)
    {
        lock (guideLock)
        {
            current = guide;
        }
        Changed?.Invoke();
    }
}
