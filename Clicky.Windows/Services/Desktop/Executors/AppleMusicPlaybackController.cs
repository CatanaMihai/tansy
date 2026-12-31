using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Automation;
using Clicky.Windows.Infrastructure;

namespace Clicky.Windows.Services.Desktop.Executors;

// Plays music by operating the Apple Music window itself. Its music:// links can open the
// search page but ignore the search text, and it has no media session until something plays.
public static class AppleMusicPlaybackController
{
    private const string TransportPlayButtonId = "TransportControl_PlayPauseStop";

    private static readonly Regex SearchResultPattern = new(
        // \s also covers the narrow no-break spaces Apple Music puts around the dot.
        @"^(?<title>.+?)\s(?<kind>Artist|Song|Album|Playlist|Station|EP)(\s·\s.*)?$",
        RegexOptions.Compiled);

    // Returns the title that was played, or null when playback could not be confirmed.
    public static Task<string?> SearchAndPlayAsync(string query, CancellationToken cancellationToken) =>
        Task.Run(() => SearchAndPlay(query, cancellationToken), cancellationToken);

    private static string? SearchAndPlay(string query, CancellationToken cancellationToken)
    {
        AutomationElement? appleMusicWindow = WaitFor(FindAppleMusicWindow, TimeSpan.FromSeconds(12), cancellationToken);
        AutomationElement? searchBox = appleMusicWindow is null
            ? null
            : WaitFor(
                () => FindElements(appleMusicWindow, ControlType.Edit).FirstOrDefault(element => element.Current.Name == "Search"),
                TimeSpan.FromSeconds(6),
                cancellationToken);
        if (appleMusicWindow is null || searchBox is null)
        {
            ClickyWindowsLogger.Log("AppleMusicPlaybackController: the Apple Music search box was not found.");
            return null;
        }

        // Enter sometimes lands while the suggestions list is still opening and does nothing, so
        // search again if the results page does not appear.
        (AutomationElement Element, Match Match)? bestResult = null;
        for (int attempt = 0; attempt < 3 && bestResult is null; attempt += 1)
        {
            if (!TrySubmitSearch(appleMusicWindow, searchBox, query))
            {
                return null;
            }

            bestResult = WaitFor(
                () => FindBestResult(appleMusicWindow, query),
                TimeSpan.FromSeconds(attempt == 0 ? 3.5 : 5),
                cancellationToken);
        }

        if (bestResult is not null)
        {
            // Results appear a few at a time, so choose again once the rest have loaded.
            Thread.Sleep(1200);
            bestResult = WaitFor(() => FindBestResult(appleMusicWindow, query), TimeSpan.FromSeconds(3), cancellationToken);
        }

        if (bestResult is null)
        {
            ClickyWindowsLogger.Log($"AppleMusicPlaybackController: no results for '{query}'.");
            return null;
        }

        string resultTitle = bestResult.Value.Match.Groups["title"].Value;
        string resultKind = bestResult.Value.Match.Groups["kind"].Value;
        ClickyWindowsLogger.Log($"AppleMusicPlaybackController: '{query}' matched {resultKind} '{resultTitle}'.");
        string nowPlayingBefore = ReadNowPlaying(appleMusicWindow);
        Invoke(bestResult.Value.Element);

        bool startedSongTrack = false;
        if (resultKind == "Song")
        {
            // Opening a song shows its album, so play that track rather than track one.
            AutomationElement? songTrack = WaitFor(
                () => FindElements(appleMusicWindow, ControlType.ListItem).FirstOrDefault(element =>
                    Regex.IsMatch(element.Current.Name, @"^Track \d+ " + Regex.Escape(resultTitle))),
                TimeSpan.FromSeconds(4),
                cancellationToken);
            startedSongTrack = songTrack is not null && TryDoubleClick(songTrack, appleMusicWindow.Current.ProcessId);
        }

        if (!startedSongTrack)
        {
            AutomationElement? playButton = WaitFor(
                () => FindElements(appleMusicWindow, ControlType.Button).FirstOrDefault(element =>
                    element.Current.Name == "Play" && element.Current.AutomationId != TransportPlayButtonId),
                TimeSpan.FromSeconds(6),
                cancellationToken);
            if (playButton is null)
            {
                ClickyWindowsLogger.Log("AppleMusicPlaybackController: the result page had no Play button.");
                return null;
            }

            Invoke(playButton);
        }

        string? confirmedNowPlaying = WaitFor(
            () =>
            {
                string nowPlaying = ReadNowPlaying(appleMusicWindow);
                bool isPlaying = FindById(appleMusicWindow, TransportPlayButtonId)?.Current.Name == "Pause";
                if (nowPlaying.StartsWith("Connecting", StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }

                bool isRequestedMusic = nowPlaying != nowPlayingBefore
                    || nowPlaying.Contains(resultTitle, StringComparison.OrdinalIgnoreCase);
                return isPlaying && nowPlaying.Length > 0 && isRequestedMusic ? nowPlaying : null;
            },
            TimeSpan.FromSeconds(8),
            cancellationToken);
        ClickyWindowsLogger.Log($"AppleMusicPlaybackController: now playing '{confirmedNowPlaying ?? "nothing confirmed"}'.");
        return confirmedNowPlaying is null ? null : resultTitle;
    }

    private static bool TrySubmitSearch(AutomationElement appleMusicWindow, AutomationElement searchBox, string query)
    {
        searchBox.SetFocus();
        ((ValuePattern)searchBox.GetCurrentPattern(ValuePattern.Pattern)).SetValue(query);
        Thread.Sleep(300);
        if (AutomationElement.FocusedElement.Current.ProcessId != appleMusicWindow.Current.ProcessId)
        {
            // Never press Enter in whichever other app has focus.
            ClickyWindowsLogger.Log("AppleMusicPlaybackController: Apple Music did not take keyboard focus.");
            return false;
        }

        System.Windows.Forms.SendKeys.SendWait("{ENTER}");
        return true;
    }

    private static AutomationElement? FindAppleMusicWindow()
    {
        foreach (System.Diagnostics.Process appleMusicProcess in System.Diagnostics.Process.GetProcessesByName("AppleMusic"))
        {
            using (appleMusicProcess)
            {
                if (appleMusicProcess.MainWindowHandle != IntPtr.Zero)
                {
                    return AutomationElement.FromHandle(appleMusicProcess.MainWindowHandle);
                }
            }
        }

        return null;
    }

    private static (AutomationElement Element, Match Match)? FindBestResult(AutomationElement appleMusicWindow, string query)
    {
        // The previous results stay visible until the page reports the new search.
        string searchStatus = FindById(appleMusicWindow, "SearchPageStatus")?.Current.Name ?? "";
        if (!searchStatus.Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        // Prefer the result containing the most words from the request, so "bass boys hannah laing"
        // finds the song and not just the artist. Ties go to Apple Music's own first choice.
        string[] queryWords = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        (AutomationElement Element, Match Match)? bestResult = null;
        // Starting at zero skips results that share no words with the request at all.
        int bestMatchingWordCount = 0;
        foreach (AutomationElement listItem in FindElements(appleMusicWindow, ControlType.ListItem))
        {
            string resultName = listItem.Current.Name;
            Match resultMatch = SearchResultPattern.Match(resultName);
            if (!resultMatch.Success || listItem.Current.AutomationId.StartsWith("Sidebar", StringComparison.Ordinal))
            {
                continue;
            }

            int matchingWordCount = queryWords.Count(queryWord => resultName.Contains(queryWord, StringComparison.OrdinalIgnoreCase));
            if (matchingWordCount > bestMatchingWordCount)
            {
                bestResult = (listItem, resultMatch);
                bestMatchingWordCount = matchingWordCount;
            }
        }

        return bestResult;
    }

    private static string ReadNowPlaying(AutomationElement appleMusicWindow) =>
        FindById(appleMusicWindow, "LCD")?.Current.Name ?? "";

    private static AutomationElement? FindById(AutomationElement appleMusicWindow, string automationId) =>
        appleMusicWindow.FindFirst(
            TreeScope.Descendants,
            new PropertyCondition(AutomationElement.AutomationIdProperty, automationId));

    private static IEnumerable<AutomationElement> FindElements(AutomationElement appleMusicWindow, ControlType controlType) =>
        appleMusicWindow
            .FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, controlType))
            .Cast<AutomationElement>();

    private static void Invoke(AutomationElement element) =>
        ((InvokePattern)element.GetCurrentPattern(InvokePattern.Pattern)).Invoke();

    // Apple Music only starts a single track on a real double-click.
    private static bool TryDoubleClick(AutomationElement track, int appleMusicProcessId)
    {
        if (track.TryGetCurrentPattern(ScrollItemPattern.Pattern, out object scrollItemPattern))
        {
            ((ScrollItemPattern)scrollItemPattern).ScrollIntoView();
            Thread.Sleep(300);
        }

        System.Windows.Rect trackBounds = track.Current.BoundingRectangle;
        if (trackBounds.IsEmpty)
        {
            return false;
        }

        System.Windows.Point trackCenter = new(
            Math.Round(trackBounds.X + (trackBounds.Width / 2)),
            Math.Round(trackBounds.Y + (trackBounds.Height / 2)));
        if (AutomationElement.FromPoint(trackCenter).Current.ProcessId != appleMusicProcessId)
        {
            ClickyWindowsLogger.Log("AppleMusicPlaybackController: another window covers the track, so it was not clicked.");
            return false;
        }

        GetCursorPos(out NativePoint originalCursorPosition);
        SetCursorPos((int)trackCenter.X, (int)trackCenter.Y);
        for (int clickIndex = 0; clickIndex < 2; clickIndex += 1)
        {
            mouse_event(MouseLeftDown, 0, 0, 0, UIntPtr.Zero);
            mouse_event(MouseLeftUp, 0, 0, 0, UIntPtr.Zero);
            Thread.Sleep(80);
        }

        Thread.Sleep(150);
        SetCursorPos(originalCursorPosition.X, originalCursorPosition.Y);
        return true;
    }

    private const uint MouseLeftDown = 0x0002;
    private const uint MouseLeftUp = 0x0004;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint point);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern void mouse_event(uint flags, uint x, uint y, uint data, UIntPtr extraInfo);

    private static T? WaitFor<T>(Func<T?> findResult, TimeSpan timeout, CancellationToken cancellationToken)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (findResult() is { } result)
                {
                    return result;
                }
            }
            catch (ElementNotAvailableException)
            {
                // The page changed while it was being read. Try again.
            }

            if (DateTime.UtcNow >= deadline)
            {
                return default;
            }

            Thread.Sleep(250);
        }
    }
}
