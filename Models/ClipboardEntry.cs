using System.Text.RegularExpressions;
using System.Windows.Media;

namespace LuminaIsland.Models;

public sealed class ClipboardEntry
{
    private static readonly Regex HexRegex = new(@"^#?([0-9A-Fa-f]{3}|[0-9A-Fa-f]{6})$", RegexOptions.Compiled);
    private static readonly Regex RgbRegex = new(@"^rgba?\(\s*(\d{1,3})\s*,\s*(\d{1,3})\s*,\s*(\d{1,3})", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public string FullText { get; }
    public string PreviewText { get; }
    public string TimeLabel { get; }
    public System.Windows.Media.Color? DetectedColor { get; }
    public SolidColorBrush? DetectedColorBrush { get; }
    public bool HasColor => DetectedColor.HasValue;

    public ClipboardEntry(string text, DateTime capturedAt)
    {
        FullText = text;
        TimeLabel = capturedAt.ToString("HH:mm");

        string singleLine = string.Join(" ", text.Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries)).Trim();
        PreviewText = singleLine.Length > 76 ? singleLine[..75] + "…" : singleLine;

        DetectedColor = TryParseColor(text.Trim());
        if (DetectedColor.HasValue)
        {
            DetectedColorBrush = new SolidColorBrush(DetectedColor.Value);
            DetectedColorBrush.Freeze();
        }
    }

    private static System.Windows.Media.Color? TryParseColor(string input)
    {
        if (string.IsNullOrWhiteSpace(input) || input.Length > 32) return null;

        var hexMatch = HexRegex.Match(input);
        if (hexMatch.Success)
        {
            string digits = hexMatch.Groups[1].Value;
            // Avoid treating plain 3-digit numbers like "123" as a color unless '#' prefix is present
            if (!input.StartsWith('#') && digits.Length == 3) return null;
            if (!input.StartsWith('#') && digits.All(char.IsDigit)) return null;

            string normalized = digits.Length == 3
                ? $"#{digits[0]}{digits[0]}{digits[1]}{digits[1]}{digits[2]}{digits[2]}"
                : $"#{digits}";
            try
            {
                var obj = System.Windows.Media.ColorConverter.ConvertFromString(normalized);
                if (obj is System.Windows.Media.Color c)
                    return System.Windows.Media.Color.FromRgb(c.R, c.G, c.B);
            }
            catch { return null; }
        }

        var rgbMatch = RgbRegex.Match(input);
        if (rgbMatch.Success &&
            byte.TryParse(rgbMatch.Groups[1].Value, out byte r) &&
            byte.TryParse(rgbMatch.Groups[2].Value, out byte g) &&
            byte.TryParse(rgbMatch.Groups[3].Value, out byte b))
        {
            return System.Windows.Media.Color.FromRgb(r, g, b);
        }

        return null;
    }
}
