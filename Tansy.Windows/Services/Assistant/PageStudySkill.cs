using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using Tansy.Windows.Contracts;
using Tansy.Windows.Infrastructure;
using Tansy.Windows.Models;
using Tansy.Windows.Models.Assistant;
using Tansy.Windows.Models.Desktop;
using Tansy.Windows.Services.Overlay;
using System.Text.RegularExpressions;
using Tansy.Windows.Services.Notes;
using Tansy.Windows.Services.Desktop;

namespace Tansy.Windows.Services.Assistant;

public sealed class PageStudySkill : IPageStudySkill
{
    // Max screenshots to capture. Each adds ~800–1200 image tokens; 10 covers most lecture PDFs.
    private const int MaxScreenshots = 10;
    private const int ScrollDelayMs = 500;
    // Only use text-equality early-stop when we have substantial extracted text.
    // For PDFs the renderer is sandboxed so UI automation returns tiny/no text — don't stop early.
    private const int MinTextCharsForEarlyStop = 500;

    private const int MaxSingleCaptureWidth = 1900;

    private readonly IChatClient chatClient;
    private readonly IScreenCaptureService screenCaptureService;
    private readonly IUiAutomationService uiAutomationService;
    private readonly NoteOverlayService noteOverlayService;
    private readonly ILearningSkill learningSkill;


    public PageStudySkill(
        IChatClient initializedChatClient,
        IScreenCaptureService initializedScreenCaptureService,
        IUiAutomationService initializedUiAutomationService,
        NoteOverlayService initializedNoteOverlayService,
        ILearningSkill initializedLearningSkill)
    {
        chatClient = initializedChatClient;
        screenCaptureService = initializedScreenCaptureService;
        uiAutomationService = initializedUiAutomationService;
        noteOverlayService = initializedNoteOverlayService;
        learningSkill = initializedLearningSkill;
    }

    public Task<ConnectorReadResult> HandleAsync(
        string normalizedTranscript,
        DesktopObservation observation,
        CancellationToken cancellationToken)
    {
        if (!LooksLikeStudyRequest(normalizedTranscript))
        {
            return Task.FromResult(new ConnectorReadResult { WasHandled = false });
        }

        // Find the best window to read — prefer a browser/PDF window over whatever
        // happens to be foreground (which might be Tansy itself or an IDE).
        WindowInfo? targetWindow = FindBestStudyTarget(observation);
        if (targetWindow is null)
        {
            return Task.FromResult(new ConnectorReadResult
            {
                WasHandled = true,
                WasSuccessful = false,
                SpokenResponse = "i couldn't find a browser or pdf window to read from. make sure edge or chrome is open with the document.",
                Summary = "page study skill: no suitable window found"
            });
        }

        string docType = InferDocumentType(targetWindow, observation.BrowserPage);
        string userRequest = normalizedTranscript;
        WindowInfo capturedWindow = targetWindow;

        // Fire and forget — return the spoken acknowledgment immediately so the user
        // hears "reading through this now" while the gather loop runs in the background.
        _ = Task.Run(async () =>
        {
            try
            {
                await GatherAndSummarizeAsync(capturedWindow, userRequest, docType, cancellationToken);
            }
            catch (Exception ex)
            {
                TansyWindowsLogger.LogException("PageStudySkill.GatherAndSummarize", ex);
                noteOverlayService.ShowNote("Study Notes", "something went wrong reading the document. please try again.");
            }
        }, cancellationToken);

        return Task.FromResult(new ConnectorReadResult
        {
            WasHandled = true,
            WasSuccessful = true,
            SpokenResponse = "Reading through the whole thing now. I'll put the notes on your screen in a minute.",
            Summary = $"page study skill: gathering {docType} content"
        });
    }

    private async Task GatherAndSummarizeAsync(
        WindowInfo window,
        string userRequest,
        string docType,
        CancellationToken ct)
    {
        // Scroll to top
        if (WindowActivator.BringToFront(window.Handle))
        {
            KeyboardInput.TryPress("ctrl", "home");
        }

        await Task.Delay(400, ct);

        List<CompanionScreenCapture> screenshots = [];
        StringBuilder textAccumulator = new();
        string previousTextChunk = "";
        bool reachedEnd = false;

        for (int pass = 0; pass < MaxScreenshots && !reachedEnd; pass++)
        {
            // Focus the target window and let it render before capturing
            if (!WindowActivator.BringToFront(window.Handle))
            {
                break;
            }

            await Task.Delay(250, ct);

            // The left and right sides together cover an ultrawide window at a readable size.
            List<CompanionScreenCapture> pageCaptures = window.Width > MaxSingleCaptureWidth
                ? new[]
                    {
                        screenCaptureService.CaptureWindowCloseUp(window, window.Left),
                        screenCaptureService.CaptureWindowCloseUp(window, window.Left + window.Width)
                    }.OfType<CompanionScreenCapture>().ToList()
                : new[] { screenCaptureService.CaptureWindowCloseUp(window) }.OfType<CompanionScreenCapture>().ToList();
            if (pageCaptures.Count > 0
                && screenshots.Count > 0
                && pageCaptures[^1].ImageData.AsSpan().SequenceEqual(screenshots[^1].ImageData))
            {
                // Scrolling no longer changes anything, so this is the end of the document.
                break;
            }

            screenshots.AddRange(pageCaptures);

            // Text extraction via UI automation — works for web pages, empty for sandboxed PDF renderers
            BrowserPageSnapshot? snapshot = uiAutomationService.CaptureBrowserPageSnapshot(window);
            string textChunk = snapshot?.VisibleTextContent ?? "";
            if (!string.IsNullOrWhiteSpace(textChunk))
            {
                AppendDeduped(textAccumulator, textChunk, previousTextChunk);

                // Early-stop only when we have substantial text AND it stopped changing.
                // Skip for PDFs/sandboxed renderers that return minimal text every pass.
                if (pass > 0
                    && textAccumulator.Length >= MinTextCharsForEarlyStop
                    && string.Equals(textChunk, previousTextChunk, StringComparison.Ordinal))
                {
                    reachedEnd = true;
                }

                previousTextChunk = textChunk;
            }

            if (!reachedEnd && pass < MaxScreenshots - 1)
            {
                if (!WindowActivator.BringToFront(window.Handle))
                {
                    break;
                }

                KeyboardInput.TryPress("pagedown");
                await Task.Delay(ScrollDelayMs, ct);
            }
        }

        string accumulatedText = textAccumulator.ToString().Trim();

        // Cap text to a sensible token budget
        if (accumulatedText.Length > 10000)
        {
            accumulatedText = accumulatedText[..10000] + "\n\n[text truncated — document continues]";
        }

        TansyWindowsLogger.Log($"PageStudySkill: target='{window.Title}' ({window.ProcessName}), gathered {screenshots.Count} screenshots, {accumulatedText.Length} chars of text, docType={docType}.");

        string studyNotes = await BuildStudyNotesAsync(userRequest, accumulatedText, docType, screenshots, ct);

        Match titleLine = Regex.Match(studyNotes, @"^\W*TITLE:\s*(.+?)[\s*]*(?:\r?\n|$)", RegexOptions.IgnoreCase);
        string title = titleLine.Success ? titleLine.Groups[1].Value : "Study notes";
        studyNotes = studyNotes[titleLine.Length..].Trim();
        noteOverlayService.ShowNote(title, studyNotes);

        // Auto-save a condensed version to life_tracker
        string plainNotes = NoteMarkup.ToPlainText(studyNotes);
        string saveSnippet = plainNotes.Length > 300 ? plainNotes[..300] + "…" : plainNotes;
        try
        {
            await learningSkill.HandleAsync($"note that {saveSnippet}", ct);
        }
        catch (Exception ex)
        {
            TansyWindowsLogger.LogException("PageStudySkill: life_tracker save", ex);
        }
    }

    private async Task<string> BuildStudyNotesAsync(
        string userRequest,
        string documentText,
        string docType,
        List<CompanionScreenCapture> screenshots,
        CancellationToken ct)
    {
        const string systemPrompt =
            "You are a study assistant helping a student understand a document. " +
            "You are given screenshots of every page/section of the document (one per scroll position). " +
            "Cover the ENTIRE document across all screenshots — do not stop after the first page. " +
            "\n\nWrite study notes that explain concepts, not just name them. " +
            "For each topic: state what it is, why it matters, and how it works or is applied. " +
            "Make each point a complete, self-contained explanation, not a one-word label. " +
            "End with a section called Key takeaways that sums up the most important ideas in 3 to 6 points. " +
            "\n\nThe very first line is \"TITLE: \" and a short title for the notes. Add no other preamble. Use one main section for each topic, matching the document's structure. " +
            NoteMarkup.WritingGuide;

        string textSection = string.IsNullOrWhiteSpace(documentText)
            ? "(no text could be extracted — work from the screenshots only)"
            : $"Extracted text:\n{documentText}";

        string userPrompt =
            $"User asked: \"{userRequest}\"\n" +
            $"Document type: {docType}\n" +
            $"Number of screenshots provided: {screenshots.Count}\n\n" +
            textSection;

        ChatRequest chatRequest = new()
        {
            Model = "claude-sonnet-4-6",
            SystemPrompt = systemPrompt,
            UserPrompt = userPrompt,
            ScreenCaptures = screenshots,
            ConversationHistory = []
        };

        string finalText = await chatClient.StreamResponseAsync(chatRequest, _ => { }, ct);
        return finalText.Trim();
    }

    private static void AppendDeduped(StringBuilder accumulator, string newChunk, string previousChunk)
    {
        if (accumulator.Length == 0)
        {
            accumulator.Append(newChunk);
            return;
        }

        // Trim overlap between scroll positions (~150 chars)
        const int overlapWindow = 150;
        string overlapCandidate = previousChunk.Length >= overlapWindow
            ? previousChunk[^overlapWindow..]
            : previousChunk;

        if (!string.IsNullOrWhiteSpace(overlapCandidate))
        {
            int overlapStart = newChunk.IndexOf(overlapCandidate, StringComparison.Ordinal);
            if (overlapStart >= 0)
            {
                string freshPart = newChunk[(overlapStart + overlapCandidate.Length)..].TrimStart();
                if (!string.IsNullOrWhiteSpace(freshPart))
                {
                    accumulator.Append('\n');
                    accumulator.Append(freshPart);
                }
                return;
            }
        }

        accumulator.Append('\n');
        accumulator.Append(newChunk);
    }

    private static WindowInfo? FindBestStudyTarget(DesktopObservation observation)
    {
        // Whatever is in front is what the user means by "this document".
        if (observation.ForegroundWindow is { } activeWindow
            && (IsBrowserProcess(activeWindow.ProcessName) || activeWindow.Title.Contains(".pdf", StringComparison.OrdinalIgnoreCase)))
        {
            return activeWindow;
        }

        IReadOnlyList<WindowInfo> windows = observation.OpenWindows;

        // 1. Browser window with a PDF title (most specific match)
        WindowInfo? pdfBrowser = windows.FirstOrDefault(w =>
            IsBrowserProcess(w.ProcessName)
            && w.Title.Contains(".pdf", StringComparison.OrdinalIgnoreCase));
        if (pdfBrowser is not null) return pdfBrowser;

        // 2. Dedicated PDF reader
        WindowInfo? pdfReader = windows.FirstOrDefault(w =>
        {
            string proc = w.ProcessName.ToLowerInvariant();
            return proc.Contains("acro") || proc.Contains("foxit")
                || proc.Contains("sumatra") || proc.Contains("pdfx");
        });
        if (pdfReader is not null) return pdfReader;

        // 3. Any visible browser window (for web pages / articles)
        WindowInfo? browser = windows.FirstOrDefault(w =>
            IsBrowserProcess(w.ProcessName) && !w.IsMinimized);
        if (browser is not null) return browser;

        // 4. Fall back to foreground if it's a browser or PDF reader
        WindowInfo? fg = observation.ForegroundWindow;
        if (fg is not null && (IsBrowserProcess(fg.ProcessName) || fg.Title.Contains(".pdf", StringComparison.OrdinalIgnoreCase)))
            return fg;

        return null;
    }

    private static bool IsBrowserProcess(string processName)
    {
        string p = processName.ToLowerInvariant();
        return p.Contains("chrome") || p.Contains("msedge") || p.Contains("edge")
            || p.Contains("brave") || p.Contains("firefox") || p.Contains("opera")
            || p.Contains("vivaldi");
    }

    private static string InferDocumentType(WindowInfo window, BrowserPageSnapshot? browserPage)
    {
        string title = window.Title ?? "";
        string url = browserPage?.PageUrl ?? "";

        bool isPdfInBrowser =
            url.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)
            || url.StartsWith("blob:", StringComparison.OrdinalIgnoreCase)
            || title.Contains(".pdf", StringComparison.OrdinalIgnoreCase);

        if (isPdfInBrowser) return "PDF document";

        string proc = window.ProcessName?.ToLowerInvariant() ?? "";
        if (proc.Contains("acro") || proc.Contains("foxit") || proc.Contains("pdf") || proc.Contains("sumatra"))
            return "PDF document";

        return "web page";
    }

    private static bool LooksLikeStudyRequest(string t)
    {
        return t.Contains("explain this", StringComparison.OrdinalIgnoreCase)
            || t.Contains("explain the pdf", StringComparison.OrdinalIgnoreCase)
            || t.Contains("explain this pdf", StringComparison.OrdinalIgnoreCase)
            || t.Contains("explain this page", StringComparison.OrdinalIgnoreCase)
            || t.Contains("explain this article", StringComparison.OrdinalIgnoreCase)
            || t.Contains("explain what i'm reading", StringComparison.OrdinalIgnoreCase)
            || t.Contains("explain what's on screen", StringComparison.OrdinalIgnoreCase)
            || t.Contains("summarize this", StringComparison.OrdinalIgnoreCase)
            || t.Contains("summarise this", StringComparison.OrdinalIgnoreCase)
            || t.Contains("create study notes", StringComparison.OrdinalIgnoreCase)
            || t.Contains("make study notes", StringComparison.OrdinalIgnoreCase)
            || t.Contains("study notes for this", StringComparison.OrdinalIgnoreCase)
            || t.Contains("what is this about", StringComparison.OrdinalIgnoreCase)
            || t.Contains("what does this say", StringComparison.OrdinalIgnoreCase)
            || t.Contains("what's on this page", StringComparison.OrdinalIgnoreCase)
            || t.Contains("read this and explain", StringComparison.OrdinalIgnoreCase)
            || t.Contains("read through this", StringComparison.OrdinalIgnoreCase)
            || t.Contains("whole", StringComparison.OrdinalIgnoreCase)
            || t.Contains("entire", StringComparison.OrdinalIgnoreCase)
            || t.Contains("full", StringComparison.OrdinalIgnoreCase)
            || t.Contains("all of this", StringComparison.OrdinalIgnoreCase);
    }
}
