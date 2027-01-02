using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tansy.Windows.Infrastructure;

// A list that is kept in a file between runs.
internal sealed class JsonListFile<T>(string directoryPath, string fileName)
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string filePath = Path.Combine(directoryPath, fileName);

    public List<T> Load()
    {
        if (!File.Exists(filePath))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<T>>(File.ReadAllText(filePath), SerializerOptions) ?? [];
        }
        catch (Exception exception)
        {
            // Keep the unreadable file, because the next save would otherwise replace everything in it.
            TansyWindowsLogger.LogException($"JsonListFile.Load {fileName}", exception);
            File.Copy(filePath, $"{filePath}.unreadable-{DateTime.Now:yyyyMMddHHmmss}", overwrite: true);
            return [];
        }
    }

    public void Save(IReadOnlyList<T> items)
    {
        try
        {
            Directory.CreateDirectory(directoryPath);
            string temporaryPath = $"{filePath}.new";
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(items, SerializerOptions));
            File.Move(temporaryPath, filePath, overwrite: true);
        }
        catch (Exception exception)
        {
            TansyWindowsLogger.LogException($"JsonListFile.Save {fileName}", exception);
        }
    }
}
