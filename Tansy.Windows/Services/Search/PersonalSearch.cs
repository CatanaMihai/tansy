using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Tansy.Windows.Infrastructure;
using Tansy.Windows.Models.Assistant;
using Tansy.Windows.Models.Board;
using Tansy.Windows.Models.Desktop;
using Tansy.Windows.Services.Board;
using Tansy.Windows.Services.Desktop;
using Tansy.Windows.Services.Notes;

namespace Tansy.Windows.Services.Search;

// One search across the user's documents, Tansy's notes and drawings, and what is open.
public sealed partial class PersonalSearch(NotesStore notesStore, BoardStore boardStore)
{
    private const int MaximumFiles = 12;
    private static readonly TimeSpan LongestWaitForFileNames = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan LongestWaitForContent = TimeSpan.FromSeconds(5);
    private static readonly HashSet<string> SmallWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "a", "an", "of", "for", "and", "or", "in", "on", "to", "my", "me", "about", "from", "with", "file", "files", "document", "notes", "note", "that", "this", "is", "it"
    };

    private readonly DocumentPathIndex pathIndex = new();

    // Looks through the drives ahead of time, so that the first search does not have to wait.
    public void Prepare() => _ = pathIndex.GetFilesAsync();

    public async Task<string> SearchAsync(string query, DesktopObservation observation, CancellationToken cancellationToken)
    {
        string[] words = WordPattern().Matches(query).Select(match => match.Value.ToLowerInvariant()).Distinct().ToArray();
        string[] usefulWords = words.Where(word => !SmallWords.Contains(word)).ToArray();
        words = usefulWords.Length > 0 ? usefulWords : words;
        if (words.Length == 0)
        {
            return "Nothing to search for.";
        }

        Task<List<string>> byContent = Task.Run(() => SearchInsideFiles(words), cancellationToken);
        Task<List<string>> byName = SearchFileNamesAsync(words);
        Task<List<string>> openPages = Task.Run(() => SearchOpenPages(words, observation), cancellationToken);

        StringBuilder results = new();
        AppendSection(results, "Notes and drawings", SearchNotes(words).Concat(SearchDrawings(words)).ToList());
        AppendSection(results, "Open now", await openPages);
        List<string> files = (await byName).Concat(await WaitForContentAsync(byContent)).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaximumFiles).ToList();
        AppendSection(results, "Files, best match first", files.Select(DescribeFile).ToList());
        return results.Length > 0 ? results.ToString().Trim() : $"Nothing found for \"{query}\" in files, notes, drawings or open pages.";
    }

    // ── Files ─────────────────────────────────────────────────────────

    private async Task<List<string>> SearchFileNamesAsync(string[] words)
    {
        try
        {
            IReadOnlyList<string> paths = await pathIndex.GetFilesAsync().WaitAsync(LongestWaitForFileNames);
            // The folder often holds the words the file name leaves out, such as "Week 3\lecture.pdf".
            return paths
                .Select(path => (Path: path, Score: ScoreName(path, words)))
                .Where(file => file.Score > 0)
                .OrderByDescending(file => file.Score)
                .ThenByDescending(file => File.GetLastWriteTimeUtc(file.Path))
                .Take(MaximumFiles / 2)
                .Select(file => file.Path)
                .ToList();
        }
        catch (TimeoutException)
        {
            TansyWindowsLogger.Log("PersonalSearch: still looking through the drives, so this search left file names out.");
            return [];
        }
    }

    private static double ScoreName(string path, string[] words)
    {
        HashSet<string> nameWords = SplitWords(Path.GetFileNameWithoutExtension(path));
        HashSet<string> folderWords = SplitWords(Path.GetDirectoryName(path) ?? "");
        int nameMatches = words.Count(nameWords.Contains);
        int allMatches = words.Count(word => nameWords.Contains(word) || folderWords.Contains(word));
        bool isEnough = allMatches == words.Length || (words.Length >= 3 && allMatches >= words.Length - 1);
        return isEnough ? allMatches + (nameMatches * 0.5) : 0;
    }

    private static HashSet<string> SplitWords(string text) => WordPattern().Matches(text).Select(match => match.Value.ToLowerInvariant()).ToHashSet();

    private static async Task<List<string>> WaitForContentAsync(Task<List<string>> search)
    {
        try
        {
            return await search.WaitAsync(LongestWaitForContent);
        }
        catch (TimeoutException)
        {
            TansyWindowsLogger.Log("PersonalSearch: Windows took too long to search inside files, so only names were searched.");
            return [];
        }
    }

    // Uses the index that Windows keeps for its own search box.
    private static List<string> SearchInsideFiles(string[] words)
    {
        List<string> paths = [];
        dynamic? connection = null;
        try
        {
            connection = Activator.CreateInstance(Type.GetTypeFromProgID("ADODB.Connection", throwOnError: true)!)!;
            connection.Open("Provider=Search.CollatorDSO;Extended Properties='Application=Windows';");
            // Matching everything that starts with a very short word takes Windows many seconds.
            // The words hold only letters and digits, so they cannot change the meaning of the query.
            string condition = string.Join(" AND ", words.Select(word => word.Length > 3 ? $"\"{word}*\"" : $"\"{word}\""));
            dynamic rows = connection.Execute(
                $"SELECT TOP 100 System.ItemPathDisplay FROM SystemIndex WHERE SCOPE='file:' AND CONTAINS(*, '{condition}') ORDER BY System.Search.Rank DESC");
            while (!rows.EOF)
            {
                if (rows.Fields.Item(0).Value is string path && DocumentPathIndex.IsLikelyDocument(path) && File.Exists(path))
                {
                    paths.Add(path);
                }
                rows.MoveNext();
            }
        }
        catch (Exception exception)
        {
            // Windows search can be turned off.
            TansyWindowsLogger.LogException("PersonalSearch.SearchInsideFiles", exception);
        }
        finally
        {
            try
            {
                connection?.Close();
            }
            catch (Exception)
            {
                // It never opened.
            }
        }
        return paths;
    }

    private static string DescribeFile(string path) => $"\"{path}\" (changed {File.GetLastWriteTime(path):d MMMM yyyy})";

    // ── Notes, drawings and open pages ────────────────────────────────

    private List<string> SearchNotes(string[] words)
    {
        const int longestNote = 1500;
        return notesStore.Load()
            .Select(note => (Note: note, Score: CountMatches($"{note.Title} {note.PlainText}", words)))
            .Where(match => match.Score >= NeededMatches(words))
            .OrderByDescending(match => match.Score)
            .Take(4)
            .Select(match => $"Note \"{match.Note.Title}\" ({match.Note.SavedAt.LocalDateTime:d MMMM}): {Shorten(match.Note.PlainText, longestNote)}")
            .ToList();
    }

    private List<string> SearchDrawings(string[] words)
    {
        const int longestDrawing = 800;
        return boardStore.Load()
            .Select((page, index) => (Page: page, Number: index + 1, Text: $"{page.Title} {string.Join(" | ", page.Items.Select(item => item.Text).Where(text => text.Length > 0))}"))
            .Select(drawing => (drawing.Page, drawing.Number, drawing.Text, Score: CountMatches(drawing.Text, words)))
            .Where(match => match.Score >= NeededMatches(words))
            .OrderByDescending(match => match.Score)
            .Take(4)
            .Select(match => $"Board page {match.Number} \"{match.Page.Title}\": {Shorten(match.Text, longestDrawing)}")
            .ToList();
    }

    private static List<string> SearchOpenPages(string[] words, DesktopObservation observation)
    {
        IEnumerable<string> windows = observation.OpenWindows
            .Where(window => CountMatches(window.Title, words) >= NeededMatches(words))
            .Select(window => $"Window \"{window.Title}\" ({window.AppName}, id {window.Handle})");
        IEnumerable<string> tabs = BrowserTabSwitcher.ListTabs(observation.OpenWindows)
            .Where(tab => CountMatches(tab.Title, words) >= NeededMatches(words))
            .Select(tab => $"Browser tab \"{tab.Title}\" ({tab.Window.AppName})");
        return windows.Concat(tabs).Take(8).ToList();
    }

    private static int NeededMatches(string[] words) => words.Length <= 2 ? words.Length : words.Length - 1;

    private static int CountMatches(string text, string[] words) => words.Count(word => text.Contains(word, StringComparison.OrdinalIgnoreCase));

    private static string Shorten(string text, int longest) =>
        (text.Length > longest ? $"{text[..longest]}..." : text).ReplaceLineEndings(" ");

    private static void AppendSection(StringBuilder text, string heading, List<string> lines)
    {
        if (lines.Count > 0)
        {
            text.AppendLine($"{heading}:");
            lines.ForEach(line => text.AppendLine($"- {line}"));
        }
    }

    [GeneratedRegex(@"[\p{L}\p{N}]+")]
    private static partial Regex WordPattern();
}
