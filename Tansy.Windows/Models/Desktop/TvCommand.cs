namespace Tansy.Windows.Models.Desktop;

// Something to do on the television.
public sealed class TvCommand
{
    public const string PlayOnNetflix = "play_on_netflix";
    public const string OpenApp = "open_app";
    public const string Volume = "volume";
    public const string Pause = "pause";
    public const string Resume = "resume";
    public const string TurnOn = "turn_on";
    public const string TurnOff = "turn_off";
    public const string Press = "press";
    public const string HomeRenewed = "home_renewed";

    public string Name { get; init; } = "";
    // The film or series, the app, or the button.
    public string Query { get; init; } = "";
    // Tells films with the same name apart.
    public int? Year { get; init; }
    public int? VolumePercent { get; init; }
    public int? VolumeDelta { get; init; }
    public bool? Mute { get; init; }

    // These take long enough that Tansy should say something first.
    public bool TakesAWhile => Name is PlayOnNetflix or TurnOn;

    public override string ToString()
    {
        string[] parts =
        [
            Name.Replace('_', ' '),
            Query,
            Year?.ToString() ?? "",
            VolumePercent is null ? "" : $"{VolumePercent}%",
            VolumeDelta is null ? "" : $"{VolumeDelta:+0;-0}",
            Mute is null ? "" : Mute.Value ? "mute" : "unmute"
        ];
        return string.Join(" ", parts.Where(part => part.Length > 0));
    }
}
