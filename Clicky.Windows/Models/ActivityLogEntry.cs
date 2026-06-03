using WpfColor = System.Windows.Media.Color;
using WpfBrush = System.Windows.Media.Brush;
using WpfSolidColorBrush = System.Windows.Media.SolidColorBrush;

namespace Clicky.Windows.Models;

public sealed class ActivityLogEntry
{
    public required string Timestamp { get; init; }
    public required string Description { get; init; }
    public required bool WasSuccessful { get; init; }
    public string Icon => WasSuccessful ? "✓" : "✗";
    public WpfBrush IconColor => WasSuccessful
        ? new WpfSolidColorBrush(WpfColor.FromRgb(63, 185, 80))
        : new WpfSolidColorBrush(WpfColor.FromRgb(248, 81, 73));
}
