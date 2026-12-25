using System.Windows.Media;

namespace LuminaIsland.Models;

public sealed class PickedColorItem
{
    public string Hex { get; }
    public string RgbDisplay { get; }
    public string HslDisplay { get; }
    public System.Windows.Media.Color Color { get; }
    public SolidColorBrush Brush { get; }
    public double ContrastWhite { get; }
    public double ContrastBlack { get; }
    public string BestWcagBadge { get; }
    public bool IsLightColor { get; }

    public PickedColorItem(System.Windows.Media.Color color)
    {
        Color = color;
        Hex = $"#{color.R:X2}{color.G:X2}{color.B:X2}";
        RgbDisplay = $"rgb({color.R}, {color.G}, {color.B})";
        HslDisplay = ComputeHsl(color.R, color.G, color.B);

        Brush = new SolidColorBrush(color);
        Brush.Freeze();

        double lum = RelativeLuminance(color.R, color.G, color.B);
        ContrastWhite = (1.0 + 0.05) / (lum + 0.05);
        ContrastBlack = (lum + 0.05) / (0.0 + 0.05);
        IsLightColor = lum > 0.42;

        double best = Math.Max(ContrastWhite, ContrastBlack);
        string grade = best >= 7.0 ? "AAA" : best >= 4.5 ? "AA" : best >= 3.0 ? "AA+" : "LOW";
        string on = ContrastWhite >= ContrastBlack ? "W" : "B";
        BestWcagBadge = $"{grade} {best:0.0}:1 ({on})";
    }

    public static PickedColorItem? FromHex(string hex)
    {
        try
        {
            var obj = System.Windows.Media.ColorConverter.ConvertFromString(hex);
            if (obj is System.Windows.Media.Color c)
                return new PickedColorItem(System.Windows.Media.Color.FromRgb(c.R, c.G, c.B));
        }
        catch { /* ignore invalid */ }
        return null;
    }

    private static double RelativeLuminance(byte r, byte g, byte b)
    {
        static double Channel(byte v)
        {
            double s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(r) + 0.7152 * Channel(g) + 0.0722 * Channel(b);
    }

    private static string ComputeHsl(byte rByte, byte gByte, byte bByte)
    {
        double r = rByte / 255.0;
        double g = gByte / 255.0;
        double b = bByte / 255.0;

        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        double h = 0, s = 0, l = (max + min) / 2.0;

        if (Math.Abs(max - min) > 0.0001)
        {
            double d = max - min;
            s = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);

            if (Math.Abs(max - r) < 0.0001)
                h = (g - b) / d + (g < b ? 6 : 0);
            else if (Math.Abs(max - g) < 0.0001)
                h = (b - r) / d + 2;
            else
                h = (r - g) / d + 4;

            h /= 6.0;
        }

        return $"hsl({Math.Round(h * 360)}°, {Math.Round(s * 100)}%, {Math.Round(l * 100)}%)";
    }
}
