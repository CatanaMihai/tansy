using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Tansy.Windows.Configuration;
using Tansy.Windows.Infrastructure;
using Tansy.Windows.Models;
using Tansy.Windows.Models.Board;
using Size = System.Windows.Size;

namespace Tansy.Windows.Services.Board;

// The drawing board: opens its window, puts Tansy's drawings on it and tells Tansy what is there.
public sealed class BoardService(UiPreferences preferences, BoardStore store)
{
    // What fits on the screen at once. A page can go on below it.
    public const int DrawingWidth = 1200;
    public const int DrawingHeight = 760;

    private const int MaximumDescribedItems = 90;
    private const int MaximumDescribedPoints = 30;
    private const int SpaceBelowPage = 40;
    private const int LongestPictureEdge = 1400;
    // A drawing from a moment ago can still be what "it" means after the board was closed.
    private static readonly TimeSpan RecentTime = TimeSpan.FromMinutes(20);

    private BoardDocument? document;
    private BoardWindow? window;

    private BoardDocument Document => document ??= new BoardDocument(store);

    // Opens the board and gives it the keyboard.
    public void Open() => RunOnUiThread(() =>
    {
        ShowWindow();
        window!.Activate();
    });

    public void SaveNow()
    {
        window?.RememberSize();
        document?.SaveNow();
    }

    private void ShowWindow()
    {
        window ??= new BoardWindow(Document, preferences);
        window.ShowWithoutFocus();
    }

    // ── Tansy's drawings ──────────────────────────────────────────────

    public Session BeginDrawing() => new(this);

    // One drawing that may arrive in parts. Each call brings everything so far.
    public sealed class Session(BoardService board)
    {
        private BoardPage? page;
        private int drawnItemCount;
        private readonly HashSet<string> earlierIds = [];
        private readonly BoardSpacing spacing = new();

        // Off while Tansy points at things, because the view then goes along with its words.
        public bool FollowsDrawing { get; set; } = true;

        // Whether the page already had this before the drawing was added to it.
        public bool HadItem(string itemId)
        {
            lock (earlierIds)
            {
                return earlierIds.Contains(itemId);
            }
        }

        // Where to point, in physical screen pixels, or null when it cannot be seen.
        public async Task<System.Windows.Point?> FindOnScreenAsync(BoardPointer pointer) =>
            await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                board.window is { IsVisible: true } window && window.WindowState != WindowState.Minimized && (page is null || page == board.Document.CurrentPage)
                    ? window.Board.PointAt(pointer.ItemId, pointer.Detail)
                    : null);

        // Returns at once, because the words of the answer are still arriving on the calling thread.
        public void Draw(BoardDrawing drawing) => RunOnUiThread(() =>
        {
            if (drawing.IsShown == false && drawing.Items.Count == 0)
            {
                board.window?.Hide();
                return;
            }

            board.ShowWindow();
            BoardDocument document = board.Document;
            bool isFirstPart = page is null;
            page ??= drawing.StartsNewPage ? document.StartPage(drawing.Title) : document.CurrentPage;
            if (isFirstPart)
            {
                lock (earlierIds)
                {
                    earlierIds.UnionWith(page.Items.Select(item => item.Id));
                }
            }
            if (isFirstPart && drawing.ItemsToErase.Count > 0)
            {
                document.SetItems(page, BoardEditing.Remove(page.Items, drawing.ItemsToErase.ToHashSet()));
            }
            if (drawing.Title.Length > 0 && (drawing.StartsNewPage || page.Title.Length == 0))
            {
                document.Rename(page, drawing.Title);
            }

            List<BoardItem> newItems = drawing.Items.Skip(drawnItemCount)
                .Where(item => item.Kind != BoardItemKind.Text || item.Text.Length > 0)
                .Select(BoardItemView.FitToContent)
                // Something already on the page is changed where it stands.
                .Select(item => HadItem(item.Id) ? item : spacing.Place(item))
                .ToList();
            if (newItems.Count == 0)
            {
                return;
            }

            // The whole drawing is one thing to undo.
            bool isNewStep = drawnItemCount == 0 && (drawing.ItemsToErase.Count == 0 || !isFirstPart);
            drawnItemCount = drawing.Items.Count;
            document.SetItems(page, BoardEditing.Merge(page.Items, newItems), isNewStep);
            if (page == document.CurrentPage)
            {
                board.window!.ShowDrawing(newItems, BoardGeometry.GetBounds(newItems, page.Items), FollowsDrawing);
            }
        });
    }

    // ── What Tansy can see of it ──────────────────────────────────────

    public async Task<BoardContext?> DescribeAsync()
    {
        try
        {
            return await System.Windows.Application.Current.Dispatcher.InvokeAsync(Describe);
        }
        catch (Exception exception)
        {
            TansyWindowsLogger.LogException("BoardService.DescribeAsync", exception);
            return null;
        }
    }

    private BoardContext? Describe()
    {
        bool isOpen = window is { IsVisible: true } && window.WindowState != WindowState.Minimized;
        BoardPage page = Document.CurrentPage;
        if (!isOpen && (page.Items.Count == 0 || DateTimeOffset.Now - page.UpdatedAt > RecentTime))
        {
            return null;
        }

        window?.Board.FinishEditing();
        StringBuilder description = new();
        string state = !isOpen ? "closed" : window!.IsActive ? "open, and the window in use" : "open";
        description.AppendLine($"The board is {state}. It shows \"{(page.Title.Length > 0 ? page.Title : "Untitled")}\"{(page.Items.Count == 0 ? ", which is empty." : ":")}");
        foreach (BoardItem item in page.Items.Take(MaximumDescribedItems))
        {
            description.AppendLine(DescribeItem(item, page.Items));
        }
        if (page.Items.Count > MaximumDescribedItems)
        {
            description.AppendLine($"and {page.Items.Count - MaximumDescribedItems} more items");
        }
        if (page.Items.Count > 0)
        {
            description.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Everything below y {BoardGeometry.GetBounds(page.Items, page.Items).Bottom + SpaceBelowPage:0} is free."));
        }
        foreach (BoardItem mark in page.Items.Where(item => isOpen && item.IsByUser && item.IsPath))
        {
            if (window!.Board.DescribeMarkedSymbol(mark) is { Length: > 0 } symbol)
            {
                description.AppendLine($"Their mark {mark.Id} is around or under {symbol}.");
            }
        }
        if (isOpen && window!.Board.DescribePointing() is { Length: > 0 } pointing)
        {
            description.AppendLine(pointing);
        }

        // The list says what Tansy drew. What the user drew by hand has to be seen.
        bool needsPicture = isOpen && page.Items.Any(item => item.IsByUser);
        return new BoardContext { Description = description.ToString(), Picture = needsPicture ? TakePicture(page) : null };
    }

    private static string DescribeItem(BoardItem item, IReadOnlyList<BoardItem> items)
    {
        Rect bounds = BoardGeometry.GetBounds(item, items);
        string place = bounds.IsEmpty ? "" : string.Create(CultureInfo.InvariantCulture, $" x {bounds.X:0} y {bounds.Y:0} w {bounds.Width:0} h {bounds.Height:0}");
        string connection = item.From is null && item.To is null ? "" : $" from {item.From ?? "a point"} to {item.To ?? "a point"}";
        string words = item.Kind == BoardItemKind.Table ? string.Join(" / ", item.Rows.Select(row => string.Join(" | ", row))) : item.Text.Replace('\n', ' ');
        words = words.Length > 300 ? $"{words[..300]}..." : words;
        string extra = item.Kind switch
        {
            BoardItemKind.Plot when item.Plot is not null => DescribePlot(item.Plot),
            BoardItemKind.Pencil when item.IsByUser => DescribeMarkedItems(bounds, items),
            _ => ""
        };
        return $"- {item.Id}: {item.Kind.ToString().ToLowerInvariant()}{connection}{place}{(item.Color == BoardColors.Default ? "" : $" {item.Color}")}{(words.Length > 0 ? $" \"{words}\"" : "")}{(item.IsByUser ? ", by the user" : "")}{extra}";
    }

    // A graph can only be added to by drawing it again, which takes its numbers.
    private static string DescribePlot(BoardPlot plot) =>
        $"; x axis \"{plot.XLabel}\", y axis \"{plot.YLabel}\"{string.Concat(plot.Series.Select(DescribeSeries))}{string.Concat(plot.Marks.Select(DescribeMark))}";

    private static string DescribeMark(BoardPlotMark mark)
    {
        string numbers = string.Join(", ", new[] { ("x", mark.X), ("y", mark.Y), ("x2", mark.X2), ("y2", mark.Y2) }
            .Where(part => part.Item2 is not null)
            .Select(part => string.Create(CultureInfo.InvariantCulture, $"{part.Item1} {part.Item2:G5}")));
        return $"; {mark.Color} mark at {numbers} \"{mark.Text}\"";
    }

    private static string DescribeSeries(BoardSeries series)
    {
        if (series.Formula.Length > 0 && series.Points.Count > 0)
        {
            return string.Create(CultureInfo.InvariantCulture, $"; {series.Color} {series.Style.ToString().ToLowerInvariant()} \"{series.Label}\" fn \"{series.Formula}\" from {series.Points[0][0]:G5} to {series.Points[^1][0]:G5}");
        }

        IEnumerable<string> points = series.Points.Take(MaximumDescribedPoints).Select(point =>
            $"[{string.Join(",", point.Select(value => value.ToString("G5", CultureInfo.InvariantCulture)))}]");
        string rest = series.Points.Count > MaximumDescribedPoints ? $" and {series.Points.Count - MaximumDescribedPoints} more points" : "";
        return $"; {series.Color} {series.Style.ToString().ToLowerInvariant()} \"{series.Label}\" {string.Join("", points)}{rest}";
    }

    private static string DescribeMarkedItems(Rect mark, IReadOnlyList<BoardItem> items)
    {
        List<string> markedIds = items.Where(item => !item.IsPath && item.Kind != BoardItemKind.Frame && BoardGeometry.GetBounds(item, items).IntersectsWith(mark)).Select(item => item.Id).ToList();
        return markedIds.Count > 0 ? $", over or around {string.Join(", ", markedIds)}" : "";
    }

    // ── Pictures ──────────────────────────────────────────────────────

    public static BitmapSource? RenderPage(BoardPage page, double longestEdge, out Rect area)
    {
        area = Rect.Empty;
        if (page.Items.Count == 0)
        {
            return null;
        }

        area = BoardGeometry.GetBounds(page.Items, page.Items);
        area.Inflate(30, 30);
        double scale = Math.Min(longestEdge / Math.Max(area.Width, area.Height), 2);
        Canvas sheet = new() { RenderTransform = new MatrixTransform(scale, 0, 0, scale, -area.X * scale, -area.Y * scale) };
        foreach (BoardItem item in page.Items)
        {
            sheet.Children.Add(new BoardItemView(item, item.IsPath ? BoardGeometry.GetRoute(item, page.Items) : []));
        }
        Size size = new(Math.Ceiling(area.Width * scale), Math.Ceiling(area.Height * scale));
        Border frame = new() { Child = sheet, Width = size.Width, Height = size.Height, ClipToBounds = true };
        frame.SetResourceReference(Border.BackgroundProperty, "ContentBackground");
        frame.Measure(size);
        frame.Arrange(new Rect(size));
        frame.UpdateLayout();

        RenderTargetBitmap picture = new((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
        picture.Render(frame);
        return picture;
    }

    private static CompanionScreenCapture? TakePicture(BoardPage page)
    {
        if (RenderPage(page, LongestPictureEdge, out Rect area) is not { } picture)
        {
            return null;
        }

        JpegBitmapEncoder encoder = new() { QualityLevel = 80 };
        encoder.Frames.Add(BitmapFrame.Create(picture));
        using MemoryStream imageStream = new();
        encoder.Save(imageStream);
        return new CompanionScreenCapture
        {
            ImageData = imageStream.ToArray(),
            Label = string.Create(CultureInfo.InvariantCulture, $"Tansy's board, from x {area.Left:0} y {area.Top:0} in the top left corner to x {area.Right:0} y {area.Bottom:0} in board units"),
            ScreenId = "board",
            DeviceName = "",
            IsPrimary = false,
            IsCursorScreen = false,
            PlannerPixelWidth = picture.PixelWidth,
            PlannerPixelHeight = picture.PixelHeight,
            PixelWidth = picture.PixelWidth,
            PixelHeight = picture.PixelHeight,
            LogicalWidth = picture.PixelWidth,
            LogicalHeight = picture.PixelHeight,
            DpiX = 96,
            DpiY = 96,
            VirtualLeft = 0,
            VirtualTop = 0,
            ScaleFactor = 1
        };
    }

    private static void RunOnUiThread(Action action) => System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
    {
        try
        {
            action();
        }
        catch (Exception exception)
        {
            TansyWindowsLogger.LogException("BoardService", exception);
        }
    });
}
