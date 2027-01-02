using System.Text.RegularExpressions;
using Tansy.Windows.Models;

namespace Tansy.Windows.Services.Overlay;

public static partial class PointInstructionParser
{
    [GeneratedRegex(@"\[POINT:(?:none|(\d+)\s*,\s*(\d+)(?::(?!screen\d+\])([^\]:\s][^\]]*?))?(?::screen(\d+))?)\]\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex PointInstructionRegex();

    public static PointInstruction Parse(string responseText)
    {
        Match pointInstructionMatch = PointInstructionRegex().Match(responseText);

        if (!pointInstructionMatch.Success)
        {
            return new PointInstruction
            {
                SpokenText = responseText.Trim(),
                ElementLabel = null,
                ScreenNumber = null,
                PixelX = null,
                PixelY = null
            };
        }

        string spokenText = responseText[..pointInstructionMatch.Index].Trim();

        if (!pointInstructionMatch.Groups[1].Success || !pointInstructionMatch.Groups[2].Success)
        {
            return new PointInstruction
            {
                SpokenText = spokenText,
                ElementLabel = "none",
                ScreenNumber = null,
                PixelX = null,
                PixelY = null
            };
        }

        int? screenNumber = null;
        if (pointInstructionMatch.Groups[4].Success
            && int.TryParse(pointInstructionMatch.Groups[4].Value, out int parsedScreenNumber))
        {
            screenNumber = parsedScreenNumber;
        }

        return new PointInstruction
        {
            SpokenText = spokenText,
            ElementLabel = pointInstructionMatch.Groups[3].Success ? pointInstructionMatch.Groups[3].Value.Trim() : null,
            ScreenNumber = screenNumber,
            PixelX = double.Parse(pointInstructionMatch.Groups[1].Value),
            PixelY = double.Parse(pointInstructionMatch.Groups[2].Value)
        };
    }
}
