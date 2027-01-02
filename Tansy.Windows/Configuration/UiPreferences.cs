using System.IO;
using System.Text.Json;
using Tansy.Windows.Infrastructure;

namespace Tansy.Windows.Configuration;

// Choices about how Tansy looks and starts. They apply at once, unlike the runtime settings that need a restart.
public sealed class UiPreferences
{
    private const double SmallestNoteScale = 0.8;
    private const double LargestNoteScale = 1.8;
    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = true };
    private string filePath = "";

    public event Action? Changed;

    public string Appearance { get; set; } = "auto";
    public bool StartsListeningOnLaunch { get; set; } = true;
    public double NoteScale { get; set; } = 1;
    public bool OpensTvHome { get; set; } = true;
    // Null while My Home is not on the television.
    public DateTime? TvHomeRenewedOn { get; set; }
    public DateTime? TvHomeRemindedOn { get; set; }
    public double NoteWindowWidth { get; set; } = 460;
    public double NoteWindowHeight { get; set; } = 620;
    public double BoardWindowWidth { get; set; } = 1120;
    public double BoardWindowHeight { get; set; } = 800;

    public static UiPreferences Load(string directoryPath)
    {
        string path = Path.Combine(directoryPath, "ui-preferences.json");
        UiPreferences preferences = new();
        try
        {
            if (File.Exists(path))
            {
                preferences = JsonSerializer.Deserialize<UiPreferences>(File.ReadAllText(path)) ?? preferences;
            }
        }
        catch (Exception exception)
        {
            TansyWindowsLogger.LogException("UiPreferences.Load", exception);
        }
        preferences.filePath = path;
        preferences.NoteScale = Math.Clamp(preferences.NoteScale, SmallestNoteScale, LargestNoteScale);
        return preferences;
    }

    public void ChangeNoteScale(double step)
    {
        NoteScale = Math.Clamp(Math.Round(NoteScale + step, 1), SmallestNoteScale, LargestNoteScale);
        Save();
    }

    public void Save()
    {
        Changed?.Invoke();
        if (filePath.Length == 0)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
            File.WriteAllText(filePath, JsonSerializer.Serialize(this, SerializerOptions));
        }
        catch (Exception exception)
        {
            TansyWindowsLogger.LogException("UiPreferences.Save", exception);
        }
    }
}
