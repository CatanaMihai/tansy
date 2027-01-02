using System.Text.Json;
using System.Text.RegularExpressions;
using Tansy.Windows.Models.Board;
using Tansy.Windows.Services.Board;

namespace Tansy.Windows.Services.Chat.Subscription;

// Reads what a reply draws on the board, also while the reply is still arriving. Models get small
// things wrong, so an item that makes no sense is left out and the rest of the drawing is kept.
internal static partial class BoardReplyReader
{
    // Tells the model how to draw something this class can read.
    public static readonly string DrawingGuide = $$"""
        board: {"title": "...", "newPage": true, "erase": [], "items": [...]}, in that order. It appears item by item while you talk, so list the items in the order you explain them.
        - newPage false adds to the page that "The board" lists, and everything on it stays. Give new items new ids: an item with an id that is already there replaces that one. erase takes ids to remove, only when they ask for it or something is wrong. newPage true starts a fresh page for another topic, or when they ask for one. Earlier pages are kept. {"show": true} just opens the board and {"show": false} closes it.
        - The page is {{BoardService.DrawingWidth}} wide and {{BoardService.DrawingHeight}} high at first, with x to the right and y down. x and y are the top left corner of an item. It can go on downwards as far as you need, and the view follows you, so start the next part below instead of squeezing it in. Never go past the left or right edge.
        - Every item has "id" (short, such as "a1") and "type". Optional: "color" (default, blue, green, orange, red, purple), "fill": true for a light tint of it, "dashed": true, "size" for the text size, "text".
        - rect, ellipse, diamond, triangle, star: x, y, w, h. The text is centred inside and wraps. Numbered or bulleted lines in a rect line up on the left.
        - text: x, y, and w to wrap at. For headings (size 24), captions (17) and steps of working (20). Write the main formula at size 30 or more. note: a yellow sticky note with x, y, w, h. frame: a labelled box around a group.
        - arrow, line: "from" and "to" with the ids of items, which finds the edges by itself, or "points": [[x,y],[x,y]]. With both, the points are corners on the way. text is a short label in the middle.
        - curve: a smooth line through "points". For shapes that are not data.
        - table: x, y, w, "rows": [["Heading","Heading"],["cell","cell"]]. Each line in a row is about 38 high.
        - plot: a graph with real axes: x, y, w, h (usually 560 by 400, never under 420 by 320), text as its title, "xLabel", "yLabel" with the symbol and unit, "series": [{"label":"...","color":"blue","style":"line","points":[[1,100],[2,95]]}]. Styles: line, dashed, dots, bars, area (shaded down to zero), and band with [x,low,high] for a shaded range. Optional xMin, xMax, yMin, yMax, and "xNames": ["Jun","Jul"] to name x = 1, 2 and so on. Always use this for data and functions, never a drawn imitation.
          For a line or curve with a formula give "fn" instead of points, in x with numbers filled in: {"label":"...","fn":"1200 + 25*x","from":1,"to":12}. It is worked out exactly. It knows + - * / ^ ( ) sqrt exp ln log10 sin cos tan tanh abs floor pi e. A bell curve is exp(-((x-MEAN)/SD)^2/2)/(SD*sqrt(2*pi)).
          "marks" writes on the graph itself, in the graph's own units, which is what makes it understandable: {"x":3,"y":106,"text":"..."} rings a point, {"x":3,"y":100,"x2":3,"y2":106,"text":"$e_3 = +6$"} measures a gap or a step between two points, {"x":5,"text":"..."} or {"y":100,"text":"..."} is a line across, {"x":5,"x2":8,"text":"..."} shades a part. Show a width, such as one standard deviation, as a measured gap along the graph. Each takes a color. One to five marks, with up to about 25 characters each.
        - Text takes **bold**, `code` and $formulas$, written as in notes: $ŷ_{T+h} = y_T$, $x^2$, ${top}/{bottom}$.
        Room: text needs about half its size in width for each character and 1.4 times its size in height for each line. At size 18 that is 9 and 26, so a 200 by 80 box holds about two lines of 19 characters. Work out every position before writing it. Leave at least 30 between items, and 110 where an arrow has a label. Nothing may overlap, and no arrow may run through an item or text.
        """;

    private static readonly JsonSerializerOptions JsonOptions = ClaudeDesktopPlanningClient.JsonOptions;

    // ── While the reply is arriving ───────────────────────────────────

    // Everything drawn so far, or null while there is nothing complete to draw.
    public static BoardDrawing? ReadPartial(string partialReplyText)
    {
        Match board = BoardStartPattern().Match(partialReplyText);
        if (!board.Success)
        {
            return null;
        }

        int start = board.Index + board.Length;
        Match items = ItemsStartPattern().Match(partialReplyText, start);
        if (!items.Success)
        {
            return null;
        }

        List<JsonElement> completeItems = ReadCompleteObjects(partialReplyText, items.Index + items.Length);
        if (completeItems.Count == 0)
        {
            return null;
        }

        try
        {
            string beforeItems = partialReplyText[start..items.Index].Trim().TrimEnd(',');
            BoardReply reply = JsonSerializer.Deserialize<BoardReply>($"{{{beforeItems}}}", JsonOptions) ?? new BoardReply();
            reply.Items = completeItems;
            return Build(reply);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static List<JsonElement> ReadCompleteObjects(string text, int start)
    {
        List<JsonElement> objects = [];
        int depth = 0;
        int objectStart = start;
        bool isInsideString = false;
        for (int index = start; index < text.Length; index += 1)
        {
            char character = text[index];
            if (isInsideString)
            {
                if (character == '\\')
                {
                    index += 1;
                }
                isInsideString = character != '"';
            }
            else if (character == '"')
            {
                isInsideString = true;
            }
            else if (character == '{')
            {
                objectStart = depth == 0 ? index : objectStart;
                depth += 1;
            }
            else if (character == '}')
            {
                depth -= 1;
                if (depth == 0)
                {
                    try
                    {
                        objects.Add(JsonSerializer.Deserialize<JsonElement>(text[objectStart..(index + 1)]));
                    }
                    catch (JsonException)
                    {
                        // Keeps the count right, so that later items are not drawn twice.
                        objects.Add(default);
                    }
                }
            }
            else if (character == ']' && depth == 0)
            {
                break;
            }
        }
        return objects;
    }

    // ── The finished reply ────────────────────────────────────────────

    public static BoardDrawing? Read(JsonElement? board)
    {
        if (board is not { ValueKind: JsonValueKind.Object } boardElement)
        {
            return null;
        }

        try
        {
            BoardReply? reply = boardElement.Deserialize<BoardReply>(JsonOptions);
            bool drawsSomething = reply is not null && (reply.Items?.Count > 0 || reply.Erase?.Count > 0 || reply.NewPage || reply.Show is not null);
            return drawsSomething ? Build(reply!) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static BoardDrawing Build(BoardReply reply) => new()
    {
        Title = reply.Title?.Trim() ?? "",
        StartsNewPage = reply.NewPage,
        IsShown = reply.Show,
        ItemsToErase = reply.Erase ?? [],
        Items = (reply.Items ?? []).Select((item, index) => BuildItem(item, index)).ToList()
    };

    private static BoardItem BuildItem(JsonElement element, int index)
    {
        string fallbackId = $"item{index + 1}";
        try
        {
            if (element.ValueKind == JsonValueKind.Object && element.Deserialize<ItemReply>(JsonOptions) is { } reply && FindKind(reply.Type) is { } kind)
            {
                return BuildItem(reply, kind, string.IsNullOrWhiteSpace(reply.Id) ? fallbackId : reply.Id);
            }
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or FormatException)
        {
            Infrastructure.TansyWindowsLogger.Log($"BoardReplyReader: left out an item: {exception.Message}");
        }

        // An empty text takes the place of an unreadable item, to keep the count right.
        return new BoardItem { Id = fallbackId, Kind = BoardItemKind.Text };
    }

    private static BoardItem BuildItem(ItemReply reply, BoardItemKind kind, string id)
    {
        double defaultWidth = kind switch { BoardItemKind.Plot => 420, BoardItemKind.Table => 480, _ => 180 };
        double defaultHeight = kind switch { BoardItemKind.Plot => 280, BoardItemKind.Text or BoardItemKind.Table => 30, _ => 80 };
        string color = reply.Color?.Trim().ToLowerInvariant() ?? "";
        return new BoardItem
        {
            Id = id,
            Kind = kind,
            X = reply.X,
            Y = reply.Y,
            Width = reply.W > 0 ? reply.W : defaultWidth,
            Height = reply.H > 0 ? reply.H : defaultHeight,
            HasChosenWidth = kind != BoardItemKind.Text || reply.W > 0,
            Text = reply.Text?.Trim() ?? "",
            TextSize = reply.Size,
            Color = BoardColors.All.Contains(color) ? color : BoardColors.Default,
            IsFilled = reply.Fill,
            IsDashed = reply.Dashed,
            Points = ReadPairs(reply.Points).SelectMany(point => point.Take(2)).ToList(),
            From = reply.From,
            To = reply.To,
            Rows = reply.Rows?.Select(row => (IReadOnlyList<string>)row.Select(ReadCell).ToList()).ToList() ?? [],
            Plot = kind != BoardItemKind.Plot ? null : new BoardPlot
            {
                XLabel = reply.XLabel ?? "",
                YLabel = reply.YLabel ?? "",
                XMin = reply.XMin,
                XMax = reply.XMax,
                YMin = reply.YMin,
                YMax = reply.YMax,
                XNames = reply.XNames?.Select(ReadCell).ToList() ?? [],
                Series = reply.Series?.Select(series => new BoardSeries
                {
                    Label = series.Label ?? "",
                    Color = series.Color?.Trim().ToLowerInvariant() ?? "blue",
                    Style = Enum.TryParse(series.Style, ignoreCase: true, out BoardSeriesStyle style) ? style : BoardSeriesStyle.Line,
                    Formula = series.Fn?.Trim() ?? "",
                    Points = string.IsNullOrWhiteSpace(series.Fn) ? ReadPairs(series.Points) : CalculatePoints(series, reply)
                }).ToList() ?? [],
                Marks = reply.Marks?.Where(mark => mark.X is not null || mark.Y is not null).Select(mark => new BoardPlotMark
                {
                    X = mark.X,
                    Y = mark.Y,
                    X2 = mark.X2,
                    Y2 = mark.Y2,
                    Text = mark.Text?.Trim() ?? "",
                    Color = mark.Color?.Trim().ToLowerInvariant() ?? "orange"
                }).ToList() ?? []
            }
        };
    }

    private static List<IReadOnlyList<double>> CalculatePoints(SeriesReply series, ItemReply plot)
    {
        const int pointCount = 160;
        List<double> otherXValues = (plot.Series ?? []).SelectMany(other => ReadPairs(other.Points)).Select(point => point[0]).ToList();
        double from = series.From ?? plot.XMin ?? otherXValues.DefaultIfEmpty(0).Min();
        double to = series.To ?? plot.XMax ?? otherXValues.DefaultIfEmpty(10).Max();
        try
        {
            return Enumerable.Range(0, pointCount + 1)
                .Select(index => from + ((to - from) * index / pointCount))
                .Select(x => (IReadOnlyList<double>)[Math.Round(x, 6), BoardFormula.Calculate(series.Fn!, x)])
                .Where(point => double.IsFinite(point[1]))
                .ToList();
        }
        catch (FormatException exception)
        {
            // The rest of the graph is still worth drawing.
            Infrastructure.TansyWindowsLogger.Log($"BoardReplyReader: left out a curve: {exception.Message}");
            return ReadPairs(series.Points);
        }
    }

    private static BoardItemKind? FindKind(string? type) => type?.Trim().ToLowerInvariant() switch
    {
        "rect" or "rectangle" or "box" => BoardItemKind.Rectangle,
        "ellipse" or "circle" => BoardItemKind.Ellipse,
        "diamond" => BoardItemKind.Diamond,
        "triangle" => BoardItemKind.Triangle,
        "star" => BoardItemKind.Star,
        "text" => BoardItemKind.Text,
        "note" => BoardItemKind.Note,
        "frame" => BoardItemKind.Frame,
        "arrow" => BoardItemKind.Arrow,
        "line" => BoardItemKind.Line,
        "curve" => BoardItemKind.Curve,
        "table" => BoardItemKind.Table,
        "plot" or "graph" or "chart" => BoardItemKind.Plot,
        _ => null
    };

    private static List<IReadOnlyList<double>> ReadPairs(List<JsonElement>? points) => (points ?? [])
        .Where(point => point.ValueKind == JsonValueKind.Array)
        .Select(point => (IReadOnlyList<double>)point.EnumerateArray().Select(value => value.GetDouble()).Where(double.IsFinite).ToList())
        .Where(point => point.Count >= 2)
        .ToList();

    private static string ReadCell(JsonElement cell) => cell.ValueKind == JsonValueKind.String ? cell.GetString() ?? "" : cell.ToString();

    private sealed class BoardReply
    {
        public string? Title { get; set; }
        public bool NewPage { get; set; }
        public bool? Show { get; set; }
        public List<string>? Erase { get; set; }
        public List<JsonElement>? Items { get; set; }
    }

    private sealed class ItemReply
    {
        public string? Id { get; set; }
        public string? Type { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public double W { get; set; }
        public double H { get; set; }
        public double Size { get; set; }
        public string? Text { get; set; }
        public string? Color { get; set; }
        public bool Fill { get; set; }
        public bool Dashed { get; set; }
        public string? From { get; set; }
        public string? To { get; set; }
        public List<JsonElement>? Points { get; set; }
        public List<List<JsonElement>>? Rows { get; set; }
        public string? XLabel { get; set; }
        public string? YLabel { get; set; }
        public double? XMin { get; set; }
        public double? XMax { get; set; }
        public double? YMin { get; set; }
        public double? YMax { get; set; }
        public List<JsonElement>? XNames { get; set; }
        public List<SeriesReply>? Series { get; set; }
        public List<MarkReply>? Marks { get; set; }
    }

    private sealed class MarkReply
    {
        public double? X { get; set; }
        public double? Y { get; set; }
        public double? X2 { get; set; }
        public double? Y2 { get; set; }
        public string? Text { get; set; }
        public string? Color { get; set; }
    }

    private sealed class SeriesReply
    {
        public string? Label { get; set; }
        public string? Color { get; set; }
        public string? Style { get; set; }
        public string? Fn { get; set; }
        public double? From { get; set; }
        public double? To { get; set; }
        public List<JsonElement>? Points { get; set; }
    }

    [GeneratedRegex("\"board\"\\s*:\\s*\\{")]
    private static partial Regex BoardStartPattern();

    [GeneratedRegex("\"items\"\\s*:\\s*\\[")]
    private static partial Regex ItemsStartPattern();
}
