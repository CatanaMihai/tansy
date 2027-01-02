using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Tansy.Windows.Infrastructure;
using Tansy.Windows.Models.Board;

namespace Tansy.Windows.Services.Board;

// Keeps the board's pages between runs, oldest first.
public sealed class BoardStore(string directoryPath)
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    private readonly string filePath = Path.Combine(directoryPath, "board.json");

    public List<BoardPage> Load()
    {
        if (!File.Exists(filePath))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<List<BoardPage>>(File.ReadAllText(filePath), SerializerOptions) ?? [];
        }
        catch (Exception exception)
        {
            // Keep the unreadable file, because the next save would otherwise replace every drawing.
            TansyWindowsLogger.LogException("BoardStore.Load", exception);
            File.Copy(filePath, $"{filePath}.unreadable-{DateTime.Now:yyyyMMddHHmmss}", overwrite: true);
            return [];
        }
    }

    public void Save(IEnumerable<BoardPage> pages)
    {
        try
        {
            Directory.CreateDirectory(directoryPath);
            string temporaryPath = $"{filePath}.new";
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(pages.Where(page => !page.IsBlank), SerializerOptions));
            File.Move(temporaryPath, filePath, overwrite: true);
        }
        catch (Exception exception)
        {
            TansyWindowsLogger.LogException("BoardStore.Save", exception);
        }
    }
}
