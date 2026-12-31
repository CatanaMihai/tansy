using System.IO;
using System.Runtime.InteropServices;
using Clicky.Windows.Contracts;
using Clicky.Windows.Infrastructure;
using Clicky.Windows.Models.Desktop;
using Microsoft.Win32;

namespace Clicky.Windows.Services.Desktop;

public sealed class InstalledAppCatalogService : IInstalledAppCatalogService
{
    private static readonly IReadOnlyList<(string DisplayName, string[] Aliases, string[] CandidatePaths, string? UriScheme)> KnownApps =
    [
        ("Notepad", ["note pad", "text editor"], [@"C:\Windows\System32\notepad.exe", "notepad.exe"], null),
        ("Microsoft Word", ["word", "ms word", "word document"], [
            FindOfficeApp("WINWORD.EXE"),
            @"C:\Program Files\Microsoft Office\root\Office16\WINWORD.EXE",
            @"C:\Program Files (x86)\Microsoft Office\root\Office16\WINWORD.EXE",
        ], null),
        ("Microsoft Excel", ["excel", "spreadsheet", "ms excel"], [
            FindOfficeApp("EXCEL.EXE"),
            @"C:\Program Files\Microsoft Office\root\Office16\EXCEL.EXE",
        ], null),
        ("Microsoft PowerPoint", ["powerpoint", "power point", "ms powerpoint", "slides"], [
            FindOfficeApp("POWERPNT.EXE"),
            @"C:\Program Files\Microsoft Office\root\Office16\POWERPNT.EXE",
        ], null),
        ("Brave Browser", ["brave", "brave browser"], [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"BraveSoftware\Brave-Browser\Application\brave.exe"),
            @"C:\Program Files\BraveSoftware\Brave-Browser\Application\brave.exe",
            @"C:\Program Files (x86)\BraveSoftware\Brave-Browser\Application\brave.exe",
        ], null),
        ("Google Chrome", ["chrome", "google chrome"], [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Google\Chrome\Application\chrome.exe"),
            @"C:\Program Files\Google\Chrome\Application\chrome.exe",
            @"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe",
        ], null),
        ("Microsoft Edge", ["edge", "microsoft edge"], [
            @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
            @"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
        ], null),
        ("Firefox", ["firefox", "mozilla firefox"], [
            @"C:\Program Files\Mozilla Firefox\firefox.exe",
            @"C:\Program Files (x86)\Mozilla Firefox\firefox.exe",
        ], null),
        ("Apple Music", ["apple music", "itunes"], [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\AppleInc.AppleMusic_nzyj5cx40ttqa\AppleMusic.exe"),
        ], "music://"),
        ("Spotify", ["spotify"], [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\WindowsApps\SpotifyAB.SpotifyMusic_zpdnekdrzrea0\Spotify.exe"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Spotify\Spotify.exe"),
        ], "spotify:"),
        ("Visual Studio Code", ["vs code", "vscode", "code"], [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\Microsoft VS Code\Code.exe"),
            @"C:\Program Files\Microsoft VS Code\Code.exe",
        ], null),
        ("File Explorer", ["explorer", "file explorer", "files"], [@"C:\Windows\explorer.exe"], null),
        ("Calculator", ["calculator", "calc"], [@"C:\Windows\System32\calc.exe", "calc.exe"], null),
        ("Task Manager", ["task manager", "taskman"], [@"C:\Windows\System32\Taskmgr.exe"], null),
        ("Settings", ["settings", "windows settings"], [@"C:\Windows\ImmersiveControlPanel\SystemSettings.exe"], "ms-settings:"),
        ("Paint", ["paint", "ms paint"], [@"C:\Windows\System32\mspaint.exe"], null),
    ];

    private IReadOnlyList<InstalledApp>? catalogCache;

    public async Task<IReadOnlyList<InstalledApp>> GetAllInstalledAppsAsync(CancellationToken cancellationToken)
    {
        if (catalogCache is not null)
        {
            return catalogCache;
        }

        List<InstalledApp> apps = [];

        await Task.Run(() =>
        {
            apps.AddRange(EnumerateKnownApps());
            apps.AddRange(EnumerateRegistryAppPaths());
            apps.AddRange(EnumerateStartMenuApps());
            apps.AddRange(EnumerateAppsFolderAppsOnStaThread());
        }, cancellationToken);

        catalogCache = DeduplicateApps(apps);
        return catalogCache;
    }

    public async Task<IReadOnlyList<InstalledApp>> FindMatchingAppsAsync(string query, CancellationToken cancellationToken)
    {
        IReadOnlyList<InstalledApp> all = await GetAllInstalledAppsAsync(cancellationToken);
        string normalizedQuery = query.Trim().ToLowerInvariant();

        return all
            .Where(app => MatchesQuery(app, normalizedQuery))
            .OrderByDescending(app => ScoreMatch(app, normalizedQuery))
            .Take(5)
            .ToList();
    }

    private static IEnumerable<InstalledApp> EnumerateKnownApps()
    {
        foreach ((string displayName, string[] aliases, string[] candidatePaths, string? uriScheme) in KnownApps)
        {
            string? executablePath = candidatePaths.FirstOrDefault(p => !string.IsNullOrEmpty(p) && File.Exists(p));
            if (executablePath is null && candidatePaths.Length > 0)
            {
                string lastCandidate = candidatePaths[^1];
                if (!Path.IsPathRooted(lastCandidate))
                {
                    executablePath = lastCandidate;
                }
            }

            // If no executable was found but the app exposes a URI scheme (e.g.
            // Store apps like Apple Music / Spotify), still surface it so it can
            // be launched via its protocol.
            if (executablePath is null && !IsUriSchemeRegistered(uriScheme))
            {
                continue;
            }

            yield return new InstalledApp
            {
                DisplayName = displayName,
                ExecutablePath = executablePath ?? "",
                UriScheme = uriScheme,
                Aliases = aliases
            };
        }
    }

    private static bool IsUriSchemeRegistered(string? uriScheme)
    {
        if (string.IsNullOrEmpty(uriScheme))
        {
            return false;
        }

        using RegistryKey? schemeKey = Registry.ClassesRoot.OpenSubKey(uriScheme.Split(':')[0]);
        return schemeKey is not null;
    }

    private static IEnumerable<InstalledApp> EnumerateRegistryAppPaths()
    {
        const string appPathsKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths";

        using RegistryKey? baseKey = Registry.LocalMachine.OpenSubKey(appPathsKey);
        if (baseKey is null)
        {
            yield break;
        }

        foreach (string subKeyName in baseKey.GetSubKeyNames())
        {
            using RegistryKey? appKey = baseKey.OpenSubKey(subKeyName);
            string? exePath = appKey?.GetValue(null) as string;
            if (string.IsNullOrWhiteSpace(exePath))
            {
                continue;
            }

            exePath = exePath.Trim('"', ' ');
            if (!File.Exists(exePath))
            {
                continue;
            }

            string displayName = Path.GetFileNameWithoutExtension(subKeyName);
            yield return new InstalledApp
            {
                DisplayName = displayName,
                ExecutablePath = exePath,
                Aliases = []
            };
        }
    }

    private static IEnumerable<InstalledApp> EnumerateStartMenuApps()
    {
        string[] startMenuDirs =
        [
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs"),
        ];

        foreach (string startMenuDir in startMenuDirs)
        {
            if (!Directory.Exists(startMenuDir))
            {
                continue;
            }

            foreach (string lnkFile in Directory.EnumerateFiles(startMenuDir, "*.lnk", SearchOption.AllDirectories))
            {
                string displayName = Path.GetFileNameWithoutExtension(lnkFile);
                yield return new InstalledApp
                {
                    DisplayName = displayName,
                    ExecutablePath = lnkFile,
                    Aliases = []
                };
            }
        }
    }

    // Shell.Application COM only enumerates correctly from a single-threaded
    // apartment (STA). The catalog runs on a thread-pool (MTA) thread, where the
    // AppsFolder enumeration silently returns nothing — so run it on a dedicated
    // STA thread.
    private static List<InstalledApp> EnumerateAppsFolderAppsOnStaThread()
    {
        List<InstalledApp> result = [];
        Thread staThread = new(() => result = EnumerateAppsFolderApps())
        {
            IsBackground = true
        };
        staThread.SetApartmentState(ApartmentState.STA);
        staThread.Start();
        staThread.Join(TimeSpan.FromSeconds(10));
        return result;
    }

    // Enumerate EVERY app the Windows shell knows about, including Store/UWP apps
    // (e.g. the new Outlook, WhatsApp) that have no Start Menu .lnk file. Each app
    // is launched later via "explorer.exe shell:AppsFolder\<AppUserModelId>".
    private static List<InstalledApp> EnumerateAppsFolderApps()
    {
        List<InstalledApp> apps = [];

        try
        {
            Type? shellType = Type.GetTypeFromProgID("Shell.Application");
            if (shellType is null)
            {
                return apps;
            }

            dynamic? shell = Activator.CreateInstance(shellType);
            if (shell is null)
            {
                return apps;
            }

            dynamic appsFolder = shell.NameSpace("shell:AppsFolder");
            if (appsFolder is null)
            {
                return apps;
            }

            foreach (dynamic item in appsFolder.Items())
            {
                try
                {
                    string displayName = item.Name;
                    string appUserModelId = item.Path; // AUMID for Store apps, or a path

                    if (string.IsNullOrWhiteSpace(displayName) || string.IsNullOrWhiteSpace(appUserModelId))
                    {
                        continue;
                    }

                    apps.Add(new InstalledApp
                    {
                        DisplayName = displayName,
                        ExecutablePath = $"shell:AppsFolder\\{appUserModelId}",
                        Aliases = []
                    });
                }
                catch
                {
                    // Skip items that don't expose Name/Path.
                }
            }
        }
        catch (Exception exception)
        {
            ClickyWindowsLogger.LogException("InstalledAppCatalogService.EnumerateAppsFolderApps", exception);
        }

        return apps;
    }

    private static IReadOnlyList<InstalledApp> DeduplicateApps(List<InstalledApp> apps)
    {
        Dictionary<string, InstalledApp> seen = new(StringComparer.OrdinalIgnoreCase);
        foreach (InstalledApp app in apps)
        {
            if (!seen.ContainsKey(app.DisplayName))
            {
                seen[app.DisplayName] = app;
            }
        }

        return seen.Values.ToList();
    }

    private static readonly string[] GenericAppWords = ["microsoft", "app", "windows", "the", "for", "google"];

    private static bool MatchesQuery(InstalledApp app, string normalizedQuery)
    {
        string name = app.DisplayName.ToLowerInvariant();

        // Bidirectional substring: handles "Outlook" vs "microsoft outlook".
        if (name.Contains(normalizedQuery) || normalizedQuery.Contains(name))
        {
            return true;
        }

        // Word overlap on a distinctive word (e.g. "outlook", "teams", "whatsapp").
        string[] queryWords = SplitWords(normalizedQuery);
        string[] nameWords = SplitWords(name);
        if (queryWords.Any(queryWord =>
                queryWord.Length >= 4
                && !GenericAppWords.Contains(queryWord)
                && nameWords.Any(nameWord => nameWord == queryWord || nameWord.Contains(queryWord) || queryWord.Contains(nameWord))))
        {
            return true;
        }

        return app.Aliases.Any(alias => alias.Contains(normalizedQuery) || normalizedQuery.Contains(alias));
    }

    private static int ScoreMatch(InstalledApp app, string normalizedQuery)
    {
        string name = app.DisplayName.ToLowerInvariant();

        if (name == normalizedQuery)
        {
            return 100;
        }

        if (app.Aliases.Any(alias => alias == normalizedQuery))
        {
            return 95;
        }

        // The head noun of a request is usually its last word ("microsoft OUTLOOK").
        string[] queryWords = SplitWords(normalizedQuery);
        string[] nameWords = SplitWords(name);
        string? lastQueryWord = queryWords.LastOrDefault();
        if (lastQueryWord is not null && lastQueryWord.Length >= 3 && nameWords.Contains(lastQueryWord))
        {
            return 90;
        }

        if (name.StartsWith(normalizedQuery, StringComparison.Ordinal))
        {
            return 80;
        }

        if (name.Contains(normalizedQuery) || normalizedQuery.Contains(name))
        {
            return 70;
        }

        // Distinctive (non-generic) shared word.
        int distinctiveShared = queryWords.Count(queryWord =>
            queryWord.Length >= 4
            && !GenericAppWords.Contains(queryWord)
            && nameWords.Contains(queryWord));
        if (distinctiveShared > 0)
        {
            return 50 + (distinctiveShared * 5);
        }

        if (app.Aliases.Any(alias => alias.Contains(normalizedQuery)))
        {
            return 40;
        }

        return 10;
    }

    private static string[] SplitWords(string value) =>
        value.Split([' ', '-', '(', ')', '.', '_', ':'], StringSplitOptions.RemoveEmptyEntries);

    private static string FindOfficeApp(string exeName)
    {
        string[] officeDirs =
        [
            @"C:\Program Files\Microsoft Office\root\Office16",
            @"C:\Program Files (x86)\Microsoft Office\root\Office16",
            @"C:\Program Files\Microsoft Office\Office16",
            @"C:\Program Files (x86)\Microsoft Office\Office16",
        ];

        foreach (string dir in officeDirs)
        {
            string candidate = Path.Combine(dir, exeName);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return string.Empty;
    }
}
