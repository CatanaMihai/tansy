namespace Tansy.Windows.Models.Progress;

// Something Tansy teaches one step at a time on the user's own screen. CurrentStep counts from 1.
// Code is what helps with the current step, for the user to type: a shape with gaps, or the lines.
// TansyWrites is only for when they asked it to write the code for the whole guide.
public sealed record StepGuide(string Title, IReadOnlyList<string> Steps, int CurrentStep, string Code = "", bool TansyWrites = false)
{
    public bool IsOnLastStep => CurrentStep >= Steps.Count;
}

// What a reply changes about the open guide. Without Steps it only moves to another step.
public sealed record StepGuideChange(string Title, IReadOnlyList<string> Steps, int? Step, bool IsFinished, string? Code = null, bool? TansyWrites = null);
