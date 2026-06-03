using System.IO;
using System.Text.Json;

namespace Clicky.Windows.Configuration;

public sealed class WindowsAppSettingsStore
{
    private static readonly JsonSerializerOptions JsonSerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public string SettingsDirectoryPath { get; }
    public string SettingsFilePath { get; }

    public WindowsAppSettingsStore()
    {
        SettingsDirectoryPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Clicky");
        SettingsFilePath = Path.Combine(SettingsDirectoryPath, "windows-settings.json");
    }

    public WindowsAppSettings Load()
    {
        if (!File.Exists(SettingsFilePath))
        {
            return new WindowsAppSettings();
        }

        try
        {
            string settingsJson = File.ReadAllText(SettingsFilePath);
            WindowsAppSettings? loadedSettings = JsonSerializer.Deserialize<WindowsAppSettings>(settingsJson, JsonSerializerOptions);

            return loadedSettings ?? new WindowsAppSettings();
        }
        catch
        {
            return new WindowsAppSettings();
        }
    }

    public void Save(WindowsAppSettings windowsAppSettings)
    {
        Directory.CreateDirectory(SettingsDirectoryPath);
        string settingsJson = JsonSerializer.Serialize(windowsAppSettings, JsonSerializerOptions);
        File.WriteAllText(SettingsFilePath, settingsJson);
    }
}
