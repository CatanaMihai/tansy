using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.RegularExpressions;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace Tansy.Windows.Services.Tv;

// AsksWhoIsWatching is Netflix's list of profiles, and IsFrontPage is where it starts without a link.
public sealed record NetflixScreen(string HighlightedButton, bool AsksWhoIsWatching, bool IsFrontPage = false)
{
    // Only these start the film. "Play Trailer" and "Remind Me" do not.
    public bool CanStart => Regex.IsMatch(HighlightedButton, @"^\W*\w?\W*(play|resume|continue|next episode|watch)\b", RegexOptions.IgnoreCase)
        && !Regex.IsMatch(HighlightedButton, "trailer|teaser|clip", RegexOptions.IgnoreCase);
}

// Reads a picture of the television with the text recognition built into Windows, so that a
// button is only pressed when it is known which one is chosen.
public static class TvScreenReader
{
    public static async Task<NetflixScreen> ReadNetflixAsync(byte[] picture)
    {
        OcrEngine? engine = OcrEngine.TryCreateFromUserProfileLanguages();
        if (engine is null)
        {
            return new NetflixScreen("", false);
        }

        (byte[] pixels, int width, int height) = await DecodeAsync(picture);

        if (FindHighlight(pixels, width, height) is { } highlight)
        {
            string label = await ReadWordsAsync(engine, pixels, width, highlight);
            if (label.Length > 0)
            {
                return new NetflixScreen(label, false);
            }
        }

        string words = await ReadWordsAsync(engine, pixels, width, new PixelArea(0, 0, width, height));
        return new NetflixScreen(
            "",
            Regex.IsMatch(words, @"who.{0,3}s\s+watching|choose\s+a\s+profile", RegexOptions.IgnoreCase),
            Regex.IsMatch(words, @"\bmore\s+info\b", RegexOptions.IgnoreCase));
    }

    // How much the middle of the screen changed between two pictures, from 0 to 255. A playing film
    // changes by about 4 even in a quiet scene, and a paused one by less than 0.5 while its controls fade.
    public static async Task<double> MeasureChangeAsync(byte[] firstPicture, byte[] secondPicture)
    {
        (byte[] first, int width, int height) = await DecodeAsync(firstPicture);
        (byte[] second, int secondWidth, int secondHeight) = await DecodeAsync(secondPicture);
        if (width != secondWidth || height != secondHeight)
        {
            return 255;
        }

        long change = 0;
        int count = 0;
        for (int y = height * 35 / 100; y < height * 76 / 100; y += 5)
        {
            for (int x = width * 15 / 100; x < width * 84 / 100; x += 5)
            {
                int green = (((y * width) + x) * 4) + 1;
                change += Math.Abs(first[green] - second[green]);
                count += 1;
            }
        }

        return count == 0 ? 0 : (double)change / count;
    }

    private static async Task<(byte[] Pixels, int Width, int Height)> DecodeAsync(byte[] picture)
    {
        using InMemoryRandomAccessStream stream = new();
        await stream.WriteAsync(picture.AsBuffer());
        stream.Seek(0);
        BitmapDecoder decoder = await BitmapDecoder.CreateAsync(stream);
        byte[] pixels = (await decoder.GetPixelDataAsync(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Ignore,
            new BitmapTransform(),
            ExifOrientationMode.IgnoreExifOrientation,
            ColorManagementMode.DoNotColorManage)).DetachPixelData();
        return (pixels, (int)decoder.PixelWidth, (int)decoder.PixelHeight);
    }

    // Netflix fills the chosen button with white. It sits at the left, about a third of the screen wide.
    private static PixelArea? FindHighlight(byte[] pixels, int width, int height)
    {
        int shortest = width * 15 / 100;
        int longest = width * 45 / 100;
        for (int y = height * 30 / 100; y < height * 92 / 100; y += 2)
        {
            int runStart = -1;
            for (int x = 0; x < width * 60 / 100; x += 1)
            {
                int index = ((y * width) + x) * 4;
                bool isWhite = pixels[index] > 225 && pixels[index + 1] > 225 && pixels[index + 2] > 225;
                if (isWhite && runStart < 0)
                {
                    runStart = x;
                }
                else if (!isWhite && runStart >= 0)
                {
                    if (x - runStart >= shortest && x - runStart <= longest && runStart < width * 20 / 100)
                    {
                        int buttonHeight = Math.Min(height * 6 / 100, height - y);
                        return new PixelArea(runStart, y, x - runStart, buttonHeight);
                    }
                    runStart = -1;
                }
            }
        }

        return null;
    }

    private static async Task<string> ReadWordsAsync(OcrEngine engine, byte[] pixels, int width, PixelArea area)
    {
        // The recognizer misses words that touch the edge of a small picture.
        const int margin = 40;
        int pictureWidth = area.Width + (margin * 2);
        int pictureHeight = area.Height + (margin * 2);
        byte[] picture = new byte[pictureWidth * pictureHeight * 4];
        Array.Fill(picture, (byte)255);
        for (int row = 0; row < area.Height; row += 1)
        {
            Array.Copy(
                pixels,
                (((area.Y + row) * width) + area.X) * 4,
                picture,
                (((margin + row) * pictureWidth) + margin) * 4,
                area.Width * 4);
        }

        using SoftwareBitmap bitmap = SoftwareBitmap.CreateCopyFromBuffer(picture.AsBuffer(), BitmapPixelFormat.Bgra8, pictureWidth, pictureHeight);
        return (await engine.RecognizeAsync(bitmap)).Text.Trim();
    }

    private sealed record PixelArea(int X, int Y, int Width, int Height);
}
