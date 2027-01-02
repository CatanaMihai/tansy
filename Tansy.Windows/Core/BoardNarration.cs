using System.Runtime.CompilerServices;
using Tansy.Windows.Contracts;
using Tansy.Windows.Models;
using Tansy.Windows.Models.Board;
using Tansy.Windows.Services.Board;
using Tansy.Windows.Services.Desktop;
using Tansy.Windows.Services.Overlay;

namespace Tansy.Windows.Core;

// Moves Tansy's cursor over the board, or over the user's own screen, in step with its voice, like
// a teacher at a whiteboard. A sentence waits for what it is about to be drawn, because drawing can take longer than talking.
internal sealed class BoardNarration(BoardService.Session drawing, IOverlayPointerService overlayPointer, CancellationToken cancellationToken)
{
    private static readonly TimeSpan LongestWaitForDrawing = TimeSpan.FromSeconds(12);

    private readonly object stateLock = new();
    private readonly HashSet<string> drawnIds = [];
    private IReadOnlyList<BoardPointer> pointers = [];
    private IReadOnlyList<CompanionScreenCapture> screenCaptures = [];
    private TaskCompletionSource drawingChanged = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool addsToPage;
    private bool isComplete;
    private int nextPointer;
    private BoardPointer? latestPointer;
    // Words said before the answer itself, which the positions of the pointers do not count.
    private int leadInLength;

    public bool HasPointers => pointers.Count > 0;

    // Whether the last thing pointed at is on the screen and not on the board.
    public bool EndsOnScreen { get; private set; }

    // The pictures the answer is about. Its places on the screen are measured on them.
    public void UseScreens(IReadOnlyList<CompanionScreenCapture> captures) => screenCaptures = captures;

    // The voice starts counting again after it was paused.
    public void ForgetLeadIn() => leadInLength = 0;

    public void AddLeadIn(string sentence) => leadInLength += sentence.Length + 1;

    public void UsePointers(IReadOnlyList<BoardPointer> pointersSoFar)
    {
        lock (stateLock)
        {
            pointers = pointersSoFar;
        }
        if (pointersSoFar.Count > 0)
        {
            drawing.FollowsDrawing = false;
        }
    }

    public void Draw(BoardDrawing board)
    {
        drawing.Draw(board);
        lock (stateLock)
        {
            addsToPage = !board.StartsNewPage;
            drawnIds.UnionWith(board.Items.Select(item => item.Id));
        }
        ReportChange();
    }

    // Nothing more will be drawn, so there is nothing left to wait for.
    public void Complete()
    {
        isComplete = true;
        ReportChange();
    }

    private void ReportChange()
    {
        TaskCompletionSource changed = drawingChanged;
        drawingChanged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        changed.TrySetResult();
    }

    // Hands over each sentence once what it points at is on the board.
    public async IAsyncEnumerable<string> PaceAsync(IAsyncEnumerable<string> sentences, [EnumeratorCancellation] CancellationToken enumerationToken = default)
    {
        int start = 0;
        await foreach (string sentence in sentences.WithCancellation(enumerationToken))
        {
            int end = start + sentence.Length + 1;
            DateTime giveUpAt = DateTime.UtcNow + LongestWaitForDrawing;
            while (true)
            {
                // Taken before looking, so that a change in between is not missed.
                Task change = drawingChanged.Task;
                TimeSpan timeLeft = giveUpAt - DateTime.UtcNow;
                if (isComplete || timeLeft <= TimeSpan.Zero || IsDrawn(start - leadInLength, end - leadInLength))
                {
                    break;
                }
                await Task.WhenAny(change, Task.Delay(timeLeft, cancellationToken));
                cancellationToken.ThrowIfCancellationRequested();
            }
            yield return sentence;
            start = end;
        }
    }

    private bool IsDrawn(int start, int end)
    {
        lock (stateLock)
        {
            return pointers
                .Where(pointer => pointer.Position >= start && pointer.Position < end)
                .All(pointer => pointer.IsOnScreen || drawnIds.Contains(pointer.ItemId) || (addsToPage && drawing.HadItem(pointer.ItemId)));
        }
    }

    // Called with how much has been said so far.
    public void FollowVoice(int spokenLength)
    {
        int position = spokenLength - leadInLength;
        BoardPointer? current = null;
        lock (stateLock)
        {
            while (nextPointer < pointers.Count && pointers[nextPointer].Position <= position)
            {
                current = pointers[nextPointer];
                nextPointer += 1;
            }
        }
        if (current is not null)
        {
            _ = PointAtAsync(current);
        }
    }

    private System.Windows.Point? FindOnUserScreen(BoardPointer pointer)
    {
        string[] numbers = pointer.Detail.Split([',', ' '], 3, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        CompanionScreenCapture? screen = screenCaptures.FirstOrDefault(capture => capture.ScreenId.Equals(pointer.ItemId, StringComparison.OrdinalIgnoreCase));
        if (screen is null || numbers.Length < 2 || !int.TryParse(numbers[0], out int x) || !int.TryParse(numbers[1], out int y))
        {
            return null;
        }

        PointInstruction instruction = new() { SpokenText = "", ElementLabel = null, ScreenNumber = 1, PixelX = x, PixelY = y };
        return OverlayPointerService.TryResolvePhysicalTarget(instruction, [screen], out double physicalX, out double physicalY)
            ? new System.Windows.Point(physicalX, physicalY)
            : null;
    }

    // The words after the numbers in "640,210 Insert".
    private static string NameOf(BoardPointer pointer)
    {
        string[] parts = pointer.Detail.Split([',', ' '], 3, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length > 2 ? parts[2] : "";
    }

    private async Task PointAtAsync(BoardPointer pointer)
    {
        try
        {
            System.Windows.Point? target = pointer.IsOnScreen ? FindOnUserScreen(pointer) : await drawing.FindOnScreenAsync(pointer);
            if (target is { } place && !cancellationToken.IsCancellationRequested)
            {
                EndsOnScreen = pointer.IsOnScreen;
                latestPointer = pointer;
                await overlayPointer.PointToScreenAsync(place.X, place.Y, cancellationToken);
                // Sets off at once, and is put right on the way.
                if (pointer.IsOnScreen
                    && await NamedPlaceFinder.FindAsync(place, NameOf(pointer), cancellationToken) is { } exactPlace
                    && latestPointer == pointer)
                {
                    await overlayPointer.PointToScreenAsync(exactPlace.X, exactPlace.Y, cancellationToken);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The user asked something else.
        }
        catch (Exception exception)
        {
            // The explanation goes on without the cursor.
            Infrastructure.TansyWindowsLogger.LogException("BoardNarration.PointAtAsync", exception);
        }
    }
}
