using System.Globalization;
using Tansy.Windows.Models.Board;

namespace Tansy.Windows.Services.Board;

// The range of each axis of a graph, and round numbers to label it with.
internal sealed class BoardPlotScale
{
    public double XMin { get; }
    public double XMax { get; }
    public double YMin { get; }
    public double YMax { get; }

    public BoardPlotScale(BoardPlot plot)
    {
        List<double> xValues = plot.Series.SelectMany(series => series.Points).Where(point => point.Count >= 2).Select(point => point[0]).ToList();
        List<double> yValues = plot.Series
            .SelectMany(series => series.Points.Where(point => point.Count >= 2).SelectMany(point => series.Style == BoardSeriesStyle.Band ? point.Skip(1) : point.Skip(1).Take(1)))
            .ToList();
        xValues.AddRange(plot.Marks.SelectMany(mark => new[] { mark.X, mark.X2 }).OfType<double>());
        yValues.AddRange(plot.Marks.SelectMany(mark => new[] { mark.Y, mark.Y2 }).OfType<double>());
        bool hasBars = plot.Series.Any(series => series.Style == BoardSeriesStyle.Bars);
        if (hasBars || plot.Series.Any(series => series.Style == BoardSeriesStyle.Area))
        {
            // A bar that does not start at zero makes differences look larger than they are.
            yValues.Add(0);
        }

        bool hasDots = plot.Series.Any(series => series.Style == BoardSeriesStyle.Dots);
        (XMin, XMax) = ChooseRange(xValues, plot.XMin, plot.XMax, hasBars || plot.XNames.Count > 0 ? 0.5 : 0, hasDots ? 0.04 : 0);
        (YMin, YMax) = ChooseRange(yValues, plot.YMin, plot.YMax, 0, 0.06);
        if (plot.YMin is null && hasBars && yValues.Min() >= 0)
        {
            YMin = 0;
        }
    }

    private static (double Minimum, double Maximum) ChooseRange(List<double> values, double? chosenMinimum, double? chosenMaximum, double margin, double marginShare)
    {
        double lowest = values.DefaultIfEmpty(0).Min();
        double highest = values.DefaultIfEmpty(1).Max();
        double space = margin + ((highest - lowest) * marginShare);
        double minimum = chosenMinimum ?? lowest - space;
        double maximum = chosenMaximum ?? highest + space;
        return maximum > minimum ? (minimum, maximum) : (minimum - 1, minimum + 1);
    }

    public static List<(double Value, string Name)> ChooseTicks(double minimum, double maximum, int wantedCount, bool isWholeOnly = false)
    {
        double roughStep = (maximum - minimum) / wantedCount;
        double magnitude = Math.Pow(10, Math.Floor(Math.Log10(roughStep)));
        double step = new[] { 1, 2, 5, 10 }.Select(factor => factor * magnitude).First(candidate => candidate >= roughStep * 0.999);
        step = isWholeOnly ? Math.Max(step, 1) : step;
        int decimals = Math.Max(0, -(int)Math.Floor(Math.Log10(step) + 0.0001));

        List<(double, string)> ticks = [];
        for (double index = Math.Ceiling((minimum / step) - 0.0001); index * step <= maximum + (step * 0.0001); index += 1)
        {
            // Adding zero turns -0, which would be written with its minus sign, into 0.
            double value = (index * step) + 0.0;
            ticks.Add((value, Math.Round(value, Math.Min(decimals, 15)).ToString(Math.Abs(value) >= 10000 ? "#,0" : $"F{Math.Min(decimals, 8)}", CultureInfo.InvariantCulture).Replace('-', '−')));
        }
        return ticks;
    }
}
