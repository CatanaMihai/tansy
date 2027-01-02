namespace Tansy.Windows.Models.Desktop;

// What to change about one or more lights. Anything left out stays as it is.
public sealed class LightChange
{
    public IReadOnlyList<string> LightNames { get; init; } = [];
    public bool? TurnOn { get; init; }
    public int? BrightnessPercent { get; init; }
    public int? BrightnessDelta { get; init; }
    // Such as "#0000ff".
    public string? Color { get; init; }
    public int? ColorTemperatureKelvin { get; init; }

    public override string ToString()
    {
        string[] parts =
        [
            string.Join(", ", LightNames),
            TurnOn is null ? "" : TurnOn.Value ? "on" : "off",
            BrightnessPercent is null ? "" : $"{BrightnessPercent}%",
            BrightnessDelta is null ? "" : $"brightness {BrightnessDelta:+0;-0}",
            Color ?? "",
            ColorTemperatureKelvin is null ? "" : $"{ColorTemperatureKelvin}K"
        ];
        return string.Join(" ", parts.Where(part => part.Length > 0));
    }
}
