namespace Clicky.Windows.Models.Desktop;

public sealed class DesktopActionPlan
{
    public static readonly DesktopActionPlan Empty = new() { Actions = [], SuccessChecks = [] };

    public required IReadOnlyList<DesktopAction> Actions { get; init; }
    public IReadOnlyList<string> SuccessChecks { get; init; } = [];
}
