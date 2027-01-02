using System.Windows.Automation;

namespace Tansy.Windows.Services.Desktop;

// Places read from a picture can be a little off. When the thing there has a name, such as a button
// or a word on a page, this finds its exact middle.
internal static class NamedPlaceFinder
{
    private static readonly TimeSpan LongestSearch = TimeSpan.FromMilliseconds(500);
    // The guess itself first, and then around it, nearest first. In physical pixels.
    private static readonly (int X, int Y)[] Offsets =
    [
        (0, 0), (0, -18), (0, 18), (-18, 0), (18, 0),
        (0, -36), (0, 36), (-36, 0), (36, 0), (-30, -30), (30, -30), (-30, 30), (30, 30)
    ];

    // Null when nothing with that name is near, which is usual in code editors and drawings.
    public static async Task<System.Windows.Point?> FindAsync(System.Windows.Point guess, string name, CancellationToken cancellationToken)
    {
        string wantedName = WindowFinder.Simplify(name);
        if (wantedName.Length == 0)
        {
            return null;
        }

        using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task<System.Windows.Point?> search = Task.Run(() => Search(guess, wantedName, timeout.Token), CancellationToken.None);
        // An app that does not answer would hold up the search for good.
        Task first = await Task.WhenAny(search, Task.Delay(LongestSearch, cancellationToken));
        timeout.Cancel();
        return first == search ? await search : null;
    }

    private static System.Windows.Point? Search(System.Windows.Point guess, string wantedName, CancellationToken cancellationToken)
    {
        foreach ((int offsetX, int offsetY) in Offsets)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return null;
            }

            try
            {
                AutomationElement.AutomationElementInformation element =
                    AutomationElement.FromPoint(new System.Windows.Point(guess.X + offsetX, guess.Y + offsetY)).Current;
                System.Windows.Rect bounds = element.BoundingRectangle;
                // A wide element with the right name, such as a whole row, has its words on the left.
                if (WindowFinder.Simplify(element.Name) == wantedName && !bounds.IsEmpty && bounds.Width < 400 && bounds.Height < 200)
                {
                    return new System.Windows.Point(bounds.X + (bounds.Width / 2), bounds.Y + (bounds.Height / 2));
                }
            }
            catch (Exception exception) when (exception is ElementNotAvailableException or ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException)
            {
                // Nothing that can be read at this spot.
            }
        }
        return null;
    }
}
