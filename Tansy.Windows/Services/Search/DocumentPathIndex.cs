using System.IO;

namespace Tansy.Windows.Services.Search;

// The documents on every drive, found by their names. Windows only searches the places it has
// indexed, which usually leaves out other drives.
internal sealed class DocumentPathIndex
{
    private const int DeepestFolder = 9;
    private static readonly TimeSpan LongestTimeKept = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan LongestSearchTime = TimeSpan.FromSeconds(20);

    private static readonly HashSet<string> DocumentExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".docx", ".doc", ".pptx", ".ppt", ".xlsx", ".xls", ".csv", ".txt", ".md", ".html", ".htm", ".rtf", ".ipynb", ".r", ".rmd", ".sql"
    };

    private static readonly HashSet<string> SkippedFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "node_modules", "bin", "obj", "packages", "site-packages", "venv", "env", "__pycache__", "dist", "build", "tmp", "temp", "AppData",
        "Windows", "Program Files", "Program Files (x86)", "ProgramData", "Library", "steamapps", "SteamLibrary", "miniconda3", "anaconda3"
    };

    private readonly object indexLock = new();
    private Task<IReadOnlyList<string>>? files;
    private Task<IReadOnlyList<string>>? newerFiles;
    private DateTime startedAt;

    public Task<IReadOnlyList<string>> GetFilesAsync()
    {
        lock (indexLock)
        {
            if (newerFiles is { IsCompletedSuccessfully: true })
            {
                files = newerFiles;
                newerFiles = null;
            }

            // An older list is used while a new one is being made, so only the very first search waits.
            if (newerFiles is null or { IsFaulted: true } && (files is null || DateTime.UtcNow - startedAt > LongestTimeKept))
            {
                startedAt = DateTime.UtcNow;
                newerFiles = Task.Run(FindDocuments);
            }
            return files ?? newerFiles!;
        }
    }

    // Leaves out program files, which hold far more words than the user's own documents.
    public static bool IsLikelyDocument(string path) =>
        DocumentExtensions.Contains(Path.GetExtension(path))
        && !(Path.GetDirectoryName(path) ?? "").Split(Path.DirectorySeparatorChar).Any(IsSkipped);

    private static bool IsSkipped(string folderName) => folderName.StartsWith('.') || folderName.StartsWith('$') || SkippedFolders.Contains(folderName);

    private static IReadOnlyList<string> FindDocuments()
    {
        string systemDrive = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? @"C:\";
        IEnumerable<string> otherDrives = DriveInfo.GetDrives()
            .Where(drive => drive.IsReady && drive.DriveType == DriveType.Fixed && !drive.Name.Equals(systemDrive, StringComparison.OrdinalIgnoreCase))
            .Select(drive => drive.Name);
        string[] roots = [Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), .. otherDrives];

        // Drives are separate pieces of hardware, so looking through them together takes no longer.
        DateTime stopAt = DateTime.UtcNow + LongestSearchTime;
        return roots.AsParallel().WithDegreeOfParallelism(Math.Max(roots.Length, 1)).SelectMany(root => FindDocuments(root, stopAt)).ToList();
    }

    private static List<string> FindDocuments(string root, DateTime stopAt)
    {
        List<string> found = [];
        EnumerationOptions options = new() { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint };
        Queue<(string Folder, int Depth)> folders = new([(root, 0)]);
        while (folders.TryDequeue(out (string Folder, int Depth) current) && DateTime.UtcNow < stopAt)
        {
            try
            {
                found.AddRange(Directory.EnumerateFiles(current.Folder, "*", options).Where(path => DocumentExtensions.Contains(Path.GetExtension(path))));
                if (current.Depth >= DeepestFolder)
                {
                    continue;
                }
                foreach (string folder in Directory.EnumerateDirectories(current.Folder, "*", options))
                {
                    if (!IsSkipped(Path.GetFileName(folder)))
                    {
                        folders.Enqueue((folder, current.Depth + 1));
                    }
                }
            }
            catch (IOException)
            {
                // The folder disappeared or the drive was unplugged.
            }
        }
        return found;
    }
}
