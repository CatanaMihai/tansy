using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Tansy.Windows.Infrastructure;
using Tansy.Windows.Models.Board;
using Brush = System.Windows.Media.Brush;
using Cursors = System.Windows.Input.Cursors;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;
using Rectangle = System.Windows.Shapes.Rectangle;
using Size = System.Windows.Size;
using TextBox = System.Windows.Controls.TextBox;

namespace Tansy.Windows.Services.Board;

// The endless sheet: shows the current page and lets the user draw, move and write on it.
public sealed class BoardCanvas : Grid
{
    private const double SmallestZoom = 0.1;
    private const double LargestZoom = 5;
    private const double LargestFittingZoom = 1.35;
    private const double HandleSize = 10;
    private const double GridSpacing = 24;
    // Smaller than this, the writing on the board becomes hard to read.
    private const double ReadableZoom = 0.75;
    // People often take the mouse away from what they pointed at before they finish asking.
    private static readonly TimeSpan PointingTime = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan GlideTime = TimeSpan.FromMilliseconds(320);
    // Room for the tools on the left and the colours at the bottom.
    private static readonly Thickness FittingMargin = new(84, 24, 32, 72);

    private readonly Canvas itemLayer = new();
    private readonly Canvas selectionLayer = new() { IsHitTestVisible = false };
    private readonly Canvas editorLayer = new();
    private readonly Rectangle pointedSymbolMark = new() { IsHitTestVisible = false, Opacity = 0.22, RadiusX = 4, RadiusY = 4, Visibility = Visibility.Collapsed };
    private readonly MatrixTransform view = new();
    private readonly Dictionary<string, BoardItemView> itemViews = [];
    private readonly HashSet<string> selectedIds = [];

    private BoardDocument? document;
    private BoardPage? shownPage;
    private BoardTool tool;
    private double zoom = 1;
    private Vector offset;

    private (Point Place, DateTime Time)? lastMouse;
    private DateTime revealsUntil;
    private (double Zoom, Vector Offset, DateTime StartedAt)? glideStart;
    private (double Zoom, Vector Offset) glideTarget;

    private Action<Point>? dragStep;
    private Action? dragEnd;
    private IReadOnlyList<BoardItem>? itemsBeforeDrag;
    private TextBox? editor;
    private string editedItemId = "";
    private IReadOnlyList<BoardItem> copiedItems = [];

    public event Action? StateChanged;

    public BoardCanvas()
    {
        ClipToBounds = true;
        Focusable = true;
        FocusVisualStyle = null;
        itemLayer.RenderTransform = view;
        Children.Add(itemLayer);
        pointedSymbolMark.SetResourceReference(Shape.FillProperty, "Accent");
        pointedSymbolMark.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
        pointedSymbolMark.VerticalAlignment = VerticalAlignment.Top;
        Children.Add(pointedSymbolMark);
        Children.Add(selectionLayer);
        Children.Add(editorLayer);
        SizeChanged += (_, change) =>
        {
            if (change.PreviousSize.Width == 0)
            {
                ShowStartOfPage();
            }
        };
        ThemeService.ThemeChanged += InvalidateVisual;
    }

    public BoardTool Tool
    {
        get => tool;
        set
        {
            FinishEditing();
            tool = value;
            if (tool != BoardTool.Select)
            {
                selectedIds.Clear();
                ShowSelection();
            }
            Cursor = ToolCursor;
            StateChanged?.Invoke();
        }
    }

    public string DrawingColor { get; private set; } = BoardColors.Default;
    public double DrawingThickness { get; private set; } = 2.5;
    public bool DrawingIsFilled { get; private set; }
    public bool HasSelection => selectedIds.Count > 0;
    public bool IsEditingText => editor is not null;

    private System.Windows.Input.Cursor ToolCursor => tool == BoardTool.Select ? Cursors.Arrow : tool == BoardTool.Text ? Cursors.IBeam : Cursors.Cross;

    public void Initialize(BoardDocument initializedDocument)
    {
        document = initializedDocument;
        document.Changed += ShowPage;
        ShowPage(document.CurrentPage);
    }

    // ── Showing the page ──────────────────────────────────────────────

    private void ShowPage(BoardPage page)
    {
        if (document is null || page != document.CurrentPage)
        {
            return;
        }

        bool isOtherPage = page != shownPage;
        if (isOtherPage)
        {
            FinishEditing();
            shownPage = page;
            selectedIds.Clear();
            itemViews.Clear();
            itemLayer.Children.Clear();
            revealsUntil = DateTime.MinValue;
        }

        HashSet<string> currentIds = page.Items.Select(item => item.Id).ToHashSet();
        foreach (string removedId in itemViews.Keys.Where(id => !currentIds.Contains(id)).ToList())
        {
            itemLayer.Children.Remove(itemViews[removedId]);
            itemViews.Remove(removedId);
        }
        selectedIds.IntersectWith(currentIds);

        foreach (BoardItem item in page.Items)
        {
            IReadOnlyList<Point> route = item.IsPath ? BoardGeometry.GetRoute(item, page.Items) : [];
            if (itemViews.TryGetValue(item.Id, out BoardItemView? shownView))
            {
                if (shownView.TryShow(item, route))
                {
                    continue;
                }
                int place = itemLayer.Children.IndexOf(shownView);
                itemLayer.Children.RemoveAt(place);
                itemViews[item.Id] = new BoardItemView(item, route);
                itemLayer.Children.Insert(place, itemViews[item.Id]);
            }
            else
            {
                itemViews[item.Id] = new BoardItemView(item, route);
                itemLayer.Children.Add(itemViews[item.Id]);
            }
        }

        if (isOtherPage)
        {
            ShowStartOfPage();
        }
        ShowSelection();
        StateChanged?.Invoke();
    }

    // Draws these items one after another, as if by hand.
    public void Reveal(IEnumerable<BoardItem> items)
    {
        if (!SystemParameters.ClientAreaAnimation)
        {
            return;
        }

        foreach (BoardItem item in items)
        {
            if (itemViews.TryGetValue(item.Id, out BoardItemView? itemView))
            {
                DateTime now = DateTime.UtcNow;
                DateTime start = revealsUntil > now ? revealsUntil : now;
                revealsUntil = start + itemView.Reveal(start - now);
            }
        }
    }

    // ── Moving around ─────────────────────────────────────────────────

    public void FitToPage(bool glides = true) => FitTo(
        shownPage is { Items.Count: > 0 } page ? BoardGeometry.GetBounds(page.Items, page.Items) : new Rect(0, 0, BoardService.DrawingWidth, BoardService.DrawingHeight),
        glides);

    // All of the page if it can be read that way, and otherwise its first screenful.
    private void ShowStartOfPage()
    {
        if (shownPage is not { Items.Count: > 0 } page)
        {
            FitToPage(glides: false);
            return;
        }

        Rect area = BoardGeometry.GetBounds(page.Items, page.Items);
        Rect screenful = new(area.X, area.Y, BoardService.DrawingWidth, BoardService.DrawingHeight);
        FitTo(FindFittingZoom(area) < Math.Min(ReadableZoom, FindFittingZoom(screenful)) ? screenful : area, glides: false);
    }

    // Leaves the view alone as long as the newest items can be seen. A page that has grown too long
    // to read all at once moves along with the drawing.
    public void KeepInView(Rect area)
    {
        if (area.IsEmpty)
        {
            return;
        }

        Rect visible = new(ToBoard(new Point(FittingMargin.Left - 20, 0)), ToBoard(new Point(ActualWidth, ActualHeight)));
        if (!visible.Contains(area))
        {
            Rect page = shownPage is null ? area : Rect.Union(area, BoardGeometry.GetBounds(shownPage.Items, shownPage.Items));
            Rect screenful = new(Math.Min(page.Left, area.Left), 0, BoardService.DrawingWidth, BoardService.DrawingHeight);
            double smallestZoom = Math.Min(ReadableZoom, FindFittingZoom(screenful));
            if (FindFittingZoom(page) < smallestZoom)
            {
                screenful.X = Math.Max(screenful.X, area.Right - screenful.Width);
                screenful.Y = area.Bottom - screenful.Height;
                page = Rect.Union(screenful, area);
            }
            FitTo(page, glides: true);
        }
    }

    // Brings what is pointed at into view and returns where it will be, in physical screen pixels.
    public Point? PointAt(string itemId, string detail)
    {
        if (shownPage is null || !IsVisible || !itemViews.TryGetValue(itemId, out BoardItemView? itemView))
        {
            return null;
        }

        (Point place, Rect area) = itemView.FindPointingPlace(detail);
        (double targetZoom, Vector targetOffset) = glideStart is null ? (zoom, offset) : glideTarget;
        Rect visible = new(
            (FittingMargin.Left - 20 - targetOffset.X) / targetZoom,
            -targetOffset.Y / targetZoom,
            Math.Max(ActualWidth - FittingMargin.Left + 20, 0) / targetZoom,
            Math.Max(ActualHeight - FittingMargin.Bottom, 0) / targetZoom);
        if (!visible.Contains(area) && !(visible.Contains(place) && area.Height > visible.Height))
        {
            // What comes next on a page is below, so what is pointed at goes near the top.
            const double spaceAbove = 110;
            Rect page = BoardGeometry.GetBounds(shownPage.Items, shownPage.Items);
            Rect screenful = new(page.X, area.Top - spaceAbove, Math.Max(page.Width, BoardService.DrawingWidth), BoardService.DrawingHeight);
            FitTo(area.Height > screenful.Height - spaceAbove ? Rect.Union(screenful, area) : screenful, glides: true);
            (targetZoom, targetOffset) = glideStart is null ? (zoom, offset) : glideTarget;
        }
        return PointToScreen(new Point((place.X * targetZoom) + targetOffset.X, (place.Y * targetZoom) + targetOffset.Y));
    }

    private void FitTo(Rect area, bool glides)
    {
        double width = ActualWidth - FittingMargin.Left - FittingMargin.Right;
        double height = ActualHeight - FittingMargin.Top - FittingMargin.Bottom;
        if (width < 50 || height < 50 || area.IsEmpty)
        {
            return;
        }

        double newZoom = FindFittingZoom(area);
        Vector newOffset = new(
            FittingMargin.Left + ((width - (area.Width * newZoom)) / 2) - (area.X * newZoom),
            FittingMargin.Top + ((height - (area.Height * newZoom)) / 2) - (area.Y * newZoom));

        glideTarget = (newZoom, newOffset);
        if (!glides || !IsVisible || !SystemParameters.ClientAreaAnimation)
        {
            StopGliding();
            SetView(newZoom, newOffset);
            return;
        }
        if (glideStart is null)
        {
            CompositionTarget.Rendering += Glide;
        }
        glideStart = (zoom, offset, DateTime.UtcNow);
    }

    private double FindFittingZoom(Rect area) => Math.Clamp(
        Math.Min(
            (ActualWidth - FittingMargin.Left - FittingMargin.Right) / Math.Max(area.Width, 1),
            (ActualHeight - FittingMargin.Top - FittingMargin.Bottom) / Math.Max(area.Height, 1)),
        SmallestZoom,
        LargestFittingZoom);

    private void Glide(object? sender, EventArgs e)
    {
        if (glideStart is not { } start)
        {
            return;
        }
        double progress = Math.Min((DateTime.UtcNow - start.StartedAt) / GlideTime, 1);
        double eased = 1 - Math.Pow(1 - progress, 3);
        SetView(start.Zoom + ((glideTarget.Zoom - start.Zoom) * eased), start.Offset + ((glideTarget.Offset - start.Offset) * eased));
        if (progress >= 1)
        {
            StopGliding();
        }
    }

    private void StopGliding()
    {
        glideStart = null;
        CompositionTarget.Rendering -= Glide;
    }

    private void SetView(double newZoom, Vector newOffset)
    {
        zoom = newZoom;
        offset = newOffset;
        view.Matrix = new Matrix(zoom, 0, 0, zoom, offset.X, offset.Y);
        ShowSelection();
        PlaceEditor();
        InvalidateVisual();
    }

    private Point ToBoard(Point screenPoint) => new((screenPoint.X - offset.X) / zoom, (screenPoint.Y - offset.Y) / zoom);

    private Rect ToScreen(Rect area) => new((area.X * zoom) + offset.X, (area.Y * zoom) + offset.Y, area.Width * zoom, area.Height * zoom);

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        StopGliding();
        e.Handled = true;
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0)
        {
            // A page can be longer than the window, so the wheel scrolls like in a document.
            bool goesSideways = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            SetView(zoom, offset + (goesSideways ? new Vector(e.Delta, 0) : new Vector(0, e.Delta)));
            return;
        }

        Point mouse = e.GetPosition(this);
        double newZoom = Math.Clamp(zoom * Math.Pow(1.0015, e.Delta), SmallestZoom, LargestZoom);
        // The point under the mouse stays where it is.
        SetView(newZoom, (Vector)mouse - ((Vector)ToBoard(mouse) * newZoom));
    }

    // A dotted sheet that moves with the drawing. Also what makes empty space clickable.
    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        Rect sheet = new(RenderSize);
        drawingContext.DrawRectangle((Brush)FindResource("ContentBackground"), null, sheet);

        double spacing = GridSpacing * zoom;
        while (spacing < 14)
        {
            spacing *= 2;
        }
        double radius = 1.1;
        DrawingBrush dots = new(new GeometryDrawing((Brush)FindResource("Stroke"), null, new EllipseGeometry(new Point(spacing / 2, spacing / 2), radius, radius)))
        {
            TileMode = TileMode.Tile,
            ViewportUnits = BrushMappingMode.Absolute,
            Viewport = new Rect(offset.X - (spacing / 2), offset.Y - (spacing / 2), spacing, spacing),
            ViewboxUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(0, 0, spacing, spacing)
        };
        drawingContext.DrawRectangle(dots, null, sheet);
    }

    // ── Mouse ─────────────────────────────────────────────────────────

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        if (shownPage is null || dragStep is not null || (editor is not null && editor.IsMouseOver))
        {
            return;
        }

        FinishEditing();
        Focus();
        StopGliding();
        Point screenPoint = e.GetPosition(this);
        Point point = ToBoard(screenPoint);
        if (e.ChangedButton == MouseButton.Middle || (e.ChangedButton == MouseButton.Left && Keyboard.IsKeyDown(Key.Space)))
        {
            StartPanning(screenPoint);
        }
        else if (e.ChangedButton != MouseButton.Left)
        {
            return;
        }
        else if (tool == BoardTool.Select)
        {
            StartSelecting(screenPoint, point, e.ClickCount);
        }
        else if (tool is BoardTool.Text or BoardTool.Note)
        {
            AddAndEdit(tool == BoardTool.Note ? BoardItemKind.Note : BoardItemKind.Text, point);
            Tool = BoardTool.Select;
            BeginEditing(shownPage.Items[^1]);
        }
        else
        {
            StartDrawing(point);
        }

        e.Handled = true;
        if (dragStep is not null)
        {
            CaptureMouse();
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        lastMouse = (e.GetPosition(this), DateTime.UtcNow);
        if (dragStep is not null)
        {
            dragStep(e.GetPosition(this));
        }
        else if (tool == BoardTool.Select)
        {
            Point screenPoint = e.GetPosition(this);
            Cursor = FindHandle(screenPoint) is { } corner
                ? corner is 0 or 3 ? Cursors.SizeNWSE : Cursors.SizeNESW
                : FindItem(screenPoint) is null ? Cursors.Arrow : Cursors.SizeAll;
        }
        ShowPointedSymbol(dragStep is null && tool == BoardTool.Select ? FindSymbol(ToBoard(e.GetPosition(this))) : null);
    }

    protected override void OnMouseLeave(MouseEventArgs e) => ShowPointedSymbol(null);

    // Lights up the single letter Tansy will take "this" to mean.
    private void ShowPointedSymbol(BoardSymbol? symbol)
    {
        pointedSymbolMark.Visibility = symbol is { IsMath: true } ? Visibility.Visible : Visibility.Collapsed;
        if (symbol is not null)
        {
            Rect bounds = ToScreen(symbol.Bounds);
            pointedSymbolMark.Width = bounds.Width + 6;
            pointedSymbolMark.Height = bounds.Height + 2;
            pointedSymbolMark.Margin = new Thickness(bounds.X - 3, bounds.Y - 1, 0, 0);
        }
    }

    private BoardSymbol? FindSymbol(Point point) =>
        shownPage is not null && BoardGeometry.FindAt(point, shownPage.Items, 6 / zoom) is { } item && itemViews.TryGetValue(item.Id, out BoardItemView? itemView)
            ? itemView.FindSymbol(point)
            : null;

    // What a small circle or underline drawn by the user is about.
    public string DescribeMarkedSymbol(BoardItem mark)
    {
        const double widestMark = 160;
        if (shownPage is null)
        {
            return "";
        }
        Rect bounds = BoardGeometry.GetBounds(mark, shownPage.Items);
        if (bounds.IsEmpty || bounds.Width > widestMark)
        {
            return "";
        }

        List<BoardItem> otherItems = shownPage.Items.Where(item => !item.IsPath).ToList();
        Point center = BoardGeometry.CenterOf(bounds);
        // An underline is below its letter.
        return new[] { center, center - new Vector(0, 8), center - new Vector(0, 16) }
            .Select(point => BoardGeometry.FindAt(point, otherItems, 4) is { } item && itemViews.TryGetValue(item.Id, out BoardItemView? itemView) ? itemView.FindSymbol(point) : null)
            .FirstOrDefault(symbol => symbol is not null)?.Describe() ?? "";
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        if (dragStep is not null)
        {
            ReleaseMouseCapture();
        }
    }

    // Also runs when another window takes the mouse, so a drag can never get stuck.
    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        Action? finish = dragEnd;
        dragStep = null;
        dragEnd = null;
        finish?.Invoke();
        itemsBeforeDrag = null;
        Cursor = ToolCursor;
    }

    // What the user points at or has selected, for questions such as "what does this mean?".
    public string DescribePointing()
    {
        if (shownPage is null)
        {
            return "";
        }

        List<string> parts = [];
        if (selectedIds.Count > 0)
        {
            parts.Add($"They have selected {string.Join(", ", selectedIds)}.");
        }
        if (lastMouse is { } mouse && (IsMouseOver || DateTime.UtcNow - mouse.Time < PointingTime))
        {
            Point point = ToBoard(mouse.Place);
            string verb = IsMouseOver ? "is" : "was a moment ago";
            BoardItem? item = BoardGeometry.FindAt(point, shownPage.Items, 14 / zoom);
            string place = item is null
                ? $"an empty part, at x {point.X:0} y {point.Y:0}"
                : item.Id + (itemViews.TryGetValue(item.Id, out BoardItemView? itemView) ? DescribePlace(itemView, point) : "");
            parts.Add($"Their mouse {verb} on {place}.");
        }
        return string.Join(" ", parts);
    }

    private static string DescribePlace(BoardItemView itemView, Point point) =>
        itemView.FindSymbol(point) is { } symbol ? $", on {symbol.Describe()}" : itemView.DescribePlotPoint(point);

    private BoardItem? FindItem(Point screenPoint) =>
        shownPage is null ? null : BoardGeometry.FindAt(ToBoard(screenPoint), shownPage.Items, 6 / zoom);

    private void StartPanning(Point start)
    {
        Vector startOffset = offset;
        Cursor = Cursors.ScrollAll;
        dragStep = current => SetView(zoom, startOffset + (current - start));
    }

    private void StartSelecting(Point screenPoint, Point point, int clickCount)
    {
        if (FindHandle(screenPoint) is { } corner)
        {
            StartResizing(corner);
            return;
        }

        bool addsToSelection = (Keyboard.Modifiers & (ModifierKeys.Shift | ModifierKeys.Control)) != 0;
        BoardItem? item = FindItem(screenPoint);
        if (clickCount == 2)
        {
            if (item is null)
            {
                AddAndEdit(BoardItemKind.Text, point);
                item = shownPage!.Items[^1];
            }
            BeginEditing(item);
            return;
        }

        if (item is null)
        {
            StartSelectionBox(screenPoint, addsToSelection);
            return;
        }

        if (addsToSelection && !selectedIds.Add(item.Id))
        {
            selectedIds.Remove(item.Id);
        }
        else if (!addsToSelection && !selectedIds.Contains(item.Id))
        {
            selectedIds.Clear();
            selectedIds.Add(item.Id);
        }
        ShowSelection();
        StateChanged?.Invoke();
        StartMoving(screenPoint);
    }

    private void StartSelectionBox(Point start, bool addsToSelection)
    {
        HashSet<string> alreadySelected = addsToSelection ? [.. selectedIds] : [];
        void SelectInside(Rect box)
        {
            Rect boardBox = new(ToBoard(box.TopLeft), ToBoard(box.BottomRight));
            selectedIds.Clear();
            selectedIds.UnionWith(alreadySelected);
            selectedIds.UnionWith(shownPage!.Items.Where(item => boardBox.Contains(BoardGeometry.GetBounds(item, shownPage.Items))).Select(item => item.Id));
            ShowSelection();
        }

        SelectInside(new Rect(start, start));
        StateChanged?.Invoke();
        dragStep = current =>
        {
            Rect box = new(start, current);
            SelectInside(box);
            AddSelectionRectangle(box, isDashed: false, fillKey: "HoverFill");
        };
        dragEnd = () =>
        {
            ShowSelection();
            StateChanged?.Invoke();
        };
    }

    private void StartMoving(Point start)
    {
        // What is inside a frame moves with it.
        List<Rect> movedFrames = shownPage!.Items
            .Where(item => item.Kind == BoardItemKind.Frame && selectedIds.Contains(item.Id))
            .Select(item => BoardGeometry.GetBounds(item, shownPage.Items))
            .ToList();
        HashSet<string> movedIds = shownPage.Items
            .Where(item => selectedIds.Contains(item.Id) || movedFrames.Any(frame => frame.Contains(BoardGeometry.GetBounds(item, shownPage.Items))))
            .Select(item => item.Id)
            .ToHashSet();

        dragStep = current =>
        {
            Vector distance = (current - start) / zoom;
            if (itemsBeforeDrag is null && (current - start).Length < 3)
            {
                return;
            }
            ShowDragStep(items => items.Select(item => movedIds.Contains(item.Id) ? BoardEditing.Move(item, distance) : item).ToList());
        };
    }

    private void StartResizing(int corner)
    {
        BoardItem item = shownPage!.Items.First(candidate => selectedIds.Contains(candidate.Id));
        Rect before = BoardGeometry.GetBounds(item, shownPage.Items);
        const double smallest = 16;
        dragStep = current =>
        {
            Point point = ToBoard(current);
            double left = corner is 0 or 2 ? Math.Min(point.X, before.Right - smallest) : before.Left;
            double right = corner is 1 or 3 ? Math.Max(point.X, before.Left + smallest) : before.Right;
            double top = corner is 0 or 1 ? Math.Min(point.Y, before.Bottom - smallest) : before.Top;
            double bottom = corner is 2 or 3 ? Math.Max(point.Y, before.Top + smallest) : before.Bottom;
            Rect after = new(new Point(left, top), new Point(right, bottom));
            ShowDragStep(items => items.Select(candidate => candidate.Id == item.Id ? BoardEditing.Resize(item, before, after) : candidate).ToList());
        };
    }

    // Each step starts from the items as they were, and the whole drag is one thing to undo.
    private void ShowDragStep(Func<IReadOnlyList<BoardItem>, IReadOnlyList<BoardItem>> change)
    {
        bool isFirstStep = itemsBeforeDrag is null;
        itemsBeforeDrag ??= shownPage!.Items;
        IReadOnlyList<BoardItem> changed = change(itemsBeforeDrag);
        // Tansy may have drawn something since the drag began.
        HashSet<string> knownIds = itemsBeforeDrag.Concat(changed).Select(item => item.Id).ToHashSet();
        document!.SetItems(shownPage!, [.. changed, .. shownPage!.Items.Where(item => !knownIds.Contains(item.Id))], isFirstStep);
    }

    // ── Drawing ───────────────────────────────────────────────────────

    private void StartDrawing(Point start)
    {
        string id = BoardEditing.CreateId();
        BoardTool startedTool = tool;
        List<double> strokePoints = [start.X, start.Y];
        string? from = startedTool == BoardTool.Arrow ? FindShapeAt(start) : null;

        dragStep = current =>
        {
            Point point = ToBoard(current);
            if (itemsBeforeDrag is null && (point - start).Length * zoom < 3)
            {
                return;
            }

            BoardItem item = new()
            {
                Id = id,
                Kind = startedTool switch
                {
                    BoardTool.Pencil => BoardItemKind.Pencil,
                    BoardTool.Arrow => BoardItemKind.Arrow,
                    BoardTool.Ellipse => BoardItemKind.Ellipse,
                    BoardTool.Triangle => BoardItemKind.Triangle,
                    BoardTool.Star => BoardItemKind.Star,
                    BoardTool.Frame => BoardItemKind.Frame,
                    _ => BoardItemKind.Rectangle
                },
                Color = DrawingColor,
                Thickness = DrawingThickness,
                IsByUser = true
            };

            if (startedTool == BoardTool.Pencil)
            {
                if ((point - new Point(strokePoints[^2], strokePoints[^1])).Length * zoom < 2.5)
                {
                    return;
                }
                strokePoints.Add(Math.Round(point.X, 1));
                strokePoints.Add(Math.Round(point.Y, 1));
                item = item with { Points = strokePoints.ToList() };
            }
            else if (startedTool == BoardTool.Arrow)
            {
                // Ending on another shape attaches the arrow, so it follows when either one moves.
                string? to = FindShapeAt(point);
                to = to == from ? null : to;
                item = item with
                {
                    From = from,
                    To = to,
                    Points = (from, to) switch
                    {
                        (not null, not null) => [],
                        (not null, null) => [point.X, point.Y],
                        (null, not null) => [start.X, start.Y],
                        _ => [start.X, start.Y, point.X, point.Y]
                    }
                };
            }
            else
            {
                Rect bounds = new(start, point);
                if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
                {
                    double side = Math.Max(bounds.Width, bounds.Height);
                    bounds = new Rect(point.X < start.X ? start.X - side : start.X, point.Y < start.Y ? start.Y - side : start.Y, side, side);
                }
                item = item with
                {
                    X = bounds.X,
                    Y = bounds.Y,
                    Width = Math.Max(bounds.Width, 8),
                    Height = Math.Max(bounds.Height, 8),
                    IsFilled = DrawingIsFilled && startedTool != BoardTool.Frame,
                    Text = startedTool == BoardTool.Frame ? "Frame" : ""
                };
            }
            ShowDragStep(items => [.. items, item]);
        };
        dragEnd = () =>
        {
            // The pencil stays in hand. After a shape, people usually want to move or label it.
            if (itemsBeforeDrag is not null && startedTool != BoardTool.Pencil)
            {
                Tool = BoardTool.Select;
                selectedIds.Add(id);
                ShowSelection();
                StateChanged?.Invoke();
            }
        };
    }

    private string? FindShapeAt(Point point) =>
        (itemsBeforeDrag ?? shownPage!.Items).LastOrDefault(item =>
            !item.IsPath && item.Kind != BoardItemKind.Frame && BoardGeometry.GetBounds(item, shownPage!.Items).Contains(point))?.Id;

    private void AddAndEdit(BoardItemKind kind, Point point)
    {
        BoardItem item = new()
        {
            Id = BoardEditing.CreateId(),
            Kind = kind,
            X = point.X,
            Y = point.Y - (kind == BoardItemKind.Text ? 14 : 0),
            Width = kind == BoardItemKind.Note ? 190 : 20,
            Height = kind == BoardItemKind.Note ? 130 : 28,
            HasChosenWidth = kind == BoardItemKind.Note,
            Color = DrawingColor,
            IsByUser = true
        };
        document!.SetItems(shownPage!, [.. shownPage!.Items, item]);
    }

    // ── Colour, width and fill ────────────────────────────────────────

    public void UseColor(string color)
    {
        DrawingColor = color;
        ChangeSelection(item => item with { Color = color });
    }

    public void UseThickness(double thickness)
    {
        DrawingThickness = thickness;
        ChangeSelection(item => item with { Thickness = thickness });
    }

    public void UseFill(bool isFilled)
    {
        DrawingIsFilled = isFilled;
        ChangeSelection(item => item.IsPath || item.Kind == BoardItemKind.Frame ? item : item with { IsFilled = isFilled });
    }

    private void ChangeSelection(Func<BoardItem, BoardItem> change)
    {
        if (shownPage is not null && selectedIds.Count > 0)
        {
            document!.SetItems(shownPage, shownPage.Items.Select(item => selectedIds.Contains(item.Id) ? change(item) : item).ToList());
        }
        StateChanged?.Invoke();
    }

    // ── Keyboard ──────────────────────────────────────────────────────

    // Returns whether the key was used. Keys typed into text never get here.
    public bool HandleKey(KeyEventArgs e)
    {
        if (document is null || shownPage is null || dragStep is not null)
        {
            return false;
        }

        bool isControlDown = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        bool isShiftDown = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        if (isControlDown)
        {
            switch (e.Key)
            {
                case Key.Z when isShiftDown:
                case Key.Y:
                    document.Redo();
                    return true;
                case Key.Z:
                    document.Undo();
                    return true;
                case Key.A:
                    Tool = BoardTool.Select;
                    selectedIds.UnionWith(shownPage.Items.Select(item => item.Id));
                    ShowSelection();
                    StateChanged?.Invoke();
                    return true;
                case Key.C:
                    copiedItems = SelectedItems();
                    return true;
                case Key.V:
                    AddCopies(copiedItems);
                    return true;
                case Key.D:
                    AddCopies(SelectedItems());
                    return true;
                case Key.D0 or Key.NumPad0:
                    FitToPage();
                    return true;
                default:
                    return false;
            }
        }

        double step = isShiftDown ? 20 : 2;
        switch (e.Key)
        {
            case Key.Delete or Key.Back when HasSelection:
                document.SetItems(shownPage, BoardEditing.Remove(shownPage.Items, selectedIds));
                return true;
            case Key.Escape when tool != BoardTool.Select || HasSelection:
                Tool = BoardTool.Select;
                selectedIds.Clear();
                ShowSelection();
                StateChanged?.Invoke();
                return true;
            case Key.Enter or Key.F2 when selectedIds.Count == 1:
                BeginEditing(SelectedItems()[0]);
                return true;
            case Key.Left when HasSelection:
                ChangeSelection(item => BoardEditing.Move(item, new Vector(-step, 0)));
                return true;
            case Key.Right when HasSelection:
                ChangeSelection(item => BoardEditing.Move(item, new Vector(step, 0)));
                return true;
            case Key.Up when HasSelection:
                ChangeSelection(item => BoardEditing.Move(item, new Vector(0, -step)));
                return true;
            case Key.Down when HasSelection:
                ChangeSelection(item => BoardEditing.Move(item, new Vector(0, step)));
                return true;
        }

        BoardTool? newTool = e.Key switch
        {
            Key.V => BoardTool.Select,
            Key.P => BoardTool.Pencil,
            Key.A => BoardTool.Arrow,
            Key.R => BoardTool.Rectangle,
            Key.O => BoardTool.Ellipse,
            Key.T => BoardTool.Text,
            Key.N => BoardTool.Note,
            Key.F => BoardTool.Frame,
            _ => null
        };
        if (newTool is { } chosenTool)
        {
            Tool = chosenTool;
        }
        return newTool is not null;
    }

    private List<BoardItem> SelectedItems() => shownPage!.Items.Where(item => selectedIds.Contains(item.Id)).ToList();

    private void AddCopies(IReadOnlyList<BoardItem> items)
    {
        List<BoardItem> copies = BoardEditing.Duplicate(items, new Vector(24, 24));
        if (copies.Count == 0)
        {
            return;
        }
        document!.SetItems(shownPage!, [.. shownPage!.Items, .. copies]);
        selectedIds.Clear();
        selectedIds.UnionWith(copies.Select(item => item.Id));
        ShowSelection();
        StateChanged?.Invoke();
    }

    // ── Selection ─────────────────────────────────────────────────────

    private void ShowSelection()
    {
        ShowPointedSymbol(null);
        selectionLayer.Children.Clear();
        if (shownPage is null)
        {
            return;
        }
        foreach (BoardItem item in SelectedItems())
        {
            Rect bounds = ToScreen(BoardGeometry.GetBounds(item, shownPage.Items));
            bounds.Inflate(4, 4);
            AddSelectionRectangle(bounds, isDashed: true, fillKey: null);
        }
        foreach (Point corner in GetHandles())
        {
            Rectangle handle = new() { Width = HandleSize, Height = HandleSize, RadiusX = 3, RadiusY = 3, StrokeThickness = 1.5 };
            handle.SetResourceReference(Shape.FillProperty, "ContentBackground");
            handle.SetResourceReference(Shape.StrokeProperty, "Accent");
            Canvas.SetLeft(handle, corner.X - (HandleSize / 2));
            Canvas.SetTop(handle, corner.Y - (HandleSize / 2));
            selectionLayer.Children.Add(handle);
        }
    }

    private void AddSelectionRectangle(Rect bounds, bool isDashed, string? fillKey)
    {
        Rectangle outline = new() { Width = bounds.Width, Height = bounds.Height, StrokeThickness = 1.5, RadiusX = 4, RadiusY = 4 };
        outline.SetResourceReference(Shape.StrokeProperty, "Accent");
        if (isDashed)
        {
            outline.StrokeDashArray = [3, 2];
        }
        if (fillKey is not null)
        {
            outline.SetResourceReference(Shape.FillProperty, fillKey);
        }
        Canvas.SetLeft(outline, bounds.X);
        Canvas.SetTop(outline, bounds.Y);
        selectionLayer.Children.Add(outline);
    }

    // The corners, from top left to bottom right, when one thing that can change size is selected.
    private List<Point> GetHandles()
    {
        if (shownPage is null || selectedIds.Count != 1 || SelectedItems() is not [var item] || item.From is not null || item.To is not null)
        {
            return [];
        }
        Rect bounds = ToScreen(BoardGeometry.GetBounds(item, shownPage.Items));
        bounds.Inflate(4, 4);
        return [bounds.TopLeft, bounds.TopRight, bounds.BottomLeft, bounds.BottomRight];
    }

    private int? FindHandle(Point screenPoint)
    {
        int index = GetHandles().FindIndex(corner => Math.Abs(corner.X - screenPoint.X) <= HandleSize && Math.Abs(corner.Y - screenPoint.Y) <= HandleSize);
        return index < 0 ? null : index;
    }

    // ── Writing ───────────────────────────────────────────────────────

    private void BeginEditing(BoardItem item)
    {
        if (item.Kind is BoardItemKind.Table or BoardItemKind.Plot or BoardItemKind.Pencil)
        {
            return;
        }

        FinishEditing();
        selectedIds.Clear();
        ShowSelection();
        editedItemId = item.Id;
        itemViews[item.Id].Visibility = item.Kind == BoardItemKind.Text ? Visibility.Hidden : Visibility.Visible;
        editor = new TextBox
        {
            Text = item.Text,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = double.NaN,
            Padding = new Thickness(4, 3, 4, 3),
            VerticalContentAlignment = VerticalAlignment.Top
        };
        editor.PreviewKeyDown += (_, key) =>
        {
            if (key.Key == Key.Escape || (key.Key == Key.Enter && Keyboard.Modifiers.HasFlag(ModifierKeys.Control)))
            {
                key.Handled = true;
                FinishEditing();
                Focus();
            }
        };
        editor.LostKeyboardFocus += (_, _) => FinishEditing();
        editorLayer.Children.Add(editor);
        PlaceEditor();
        editor.Loaded += (_, _) =>
        {
            editor?.Focus();
            editor?.SelectAll();
        };
        StateChanged?.Invoke();
    }

    private void PlaceEditor()
    {
        if (editor is null || shownPage?.Items.FirstOrDefault(item => item.Id == editedItemId) is not { } item)
        {
            return;
        }
        Rect bounds = ToScreen(BoardGeometry.GetBounds(item, shownPage.Items));
        editor.FontSize = Math.Clamp(BoardItemView.TextSizeOf(item) * zoom, 11, 60);
        editor.Width = Math.Max(bounds.Width, item.Kind == BoardItemKind.Text && !item.HasChosenWidth ? 260 : 120);
        editor.MinHeight = item.IsPath || item.Kind == BoardItemKind.Frame ? 0 : Math.Min(bounds.Height, 400);
        Canvas.SetLeft(editor, item.IsPath ? bounds.X + ((bounds.Width - editor.Width) / 2) : bounds.X);
        Canvas.SetTop(editor, item.IsPath ? bounds.Y + (bounds.Height / 2) - 16 : bounds.Y);
    }

    public void FinishEditing()
    {
        if (editor is not { } finishedEditor)
        {
            return;
        }

        // Removing the box takes its focus away, which would call this again.
        editor = null;
        editorLayer.Children.Remove(finishedEditor);
        string text = finishedEditor.Text.Trim();
        BoardItem? item = shownPage!.Items.FirstOrDefault(candidate => candidate.Id == editedItemId);
        if (item is null)
        {
            return;
        }

        itemViews[item.Id].Visibility = Visibility.Visible;
        if (text.Length == 0 && item.Kind == BoardItemKind.Text)
        {
            document!.SetItems(shownPage, BoardEditing.Remove(shownPage.Items, new HashSet<string> { item.Id }));
        }
        else if (text != item.Text)
        {
            BoardItem changed = BoardItemView.FitToContent(item with { Text = text });
            document!.SetItems(shownPage, shownPage.Items.Select(candidate => candidate.Id == item.Id ? changed : candidate).ToList());
        }
        StateChanged?.Invoke();
    }
}
