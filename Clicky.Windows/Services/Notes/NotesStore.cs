using System.IO;
using System.Text.Json;
using Clicky.Windows.Infrastructure;
using Clicky.Windows.Models.Assistant;

namespace Clicky.Windows.Services.Notes;

// Keeps notes between runs, newest first.
public sealed class NotesStore(string directoryPath)
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly string filePath = Path.Combine(directoryPath, "notes.json");

    public IReadOnlyList<SavedNote> Load()
    {
        if (!File.Exists(filePath))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<SavedNote>>(File.ReadAllText(filePath), SerializerOptions) ?? [];
        }
        catch (Exception exception)
        {
            // Keep the unreadable file, because the next save would otherwise replace every note.
            ClickyWindowsLogger.LogException("NotesStore.Load", exception);
            File.Copy(filePath, $"{filePath}.unreadable-{DateTime.Now:yyyyMMddHHmmss}", overwrite: true);
            return [];
        }
    }

    public void Save(IEnumerable<SavedNote> notes)
    {
        try
        {
            Directory.CreateDirectory(directoryPath);
            string temporaryPath = $"{filePath}.new";
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(notes.ToList(), SerializerOptions));
            File.Move(temporaryPath, filePath, overwrite: true);
        }
        catch (Exception exception)
        {
            ClickyWindowsLogger.LogException("NotesStore.Save", exception);
        }
    }
}
