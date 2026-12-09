using System.Globalization;

namespace Orbit.Ui.Services;

/// <summary>
/// Contrast arithmetic for the colours a record carries (avatar fill, stage bar). The record colour is the
/// same in both palettes, so the label on top of it has to be measured rather than assumed.
/// </summary>
public static class OrbitColor
{
    /// <summary>The dark text colour of the light palette, used as the label on a pale fill.</summary>
    public const string DarkInk = "#1d2538";

    /// <summary>
    /// True when <see cref="DarkInk"/> reads better on this background than white. The crossover is where
    /// (L+0.05)/0.0687 (white label) and 1.05/(L+0.05) (ink label) are equal: L is about 0.2186. A colour
    /// this parser cannot read keeps the white label, which is what these fills were always drawn with.
    /// </summary>
    public static bool NeedsDarkLabel(string color) =>
        TryLuminance(color, out var lum) && lum > 0.2186d;

    /// <summary>Relative luminance of a `#rgb`, `#rrggbb` or `hsl(h s% l%)` colour, as CSS defines it.</summary>
    private static bool TryLuminance(string color, out double lum)
    {
        lum = 0;
        var value = color.Trim().ToLowerInvariant();
        double r, g, b;

        if (value.StartsWith('#'))
        {
            if (!TryHex(value[1..], out var packed)) return false;
            r = (packed >> 16) & 0xff;
            g = (packed >> 8) & 0xff;
            b = packed & 0xff;
        }
        else if (value.StartsWith("hsl"))
        {
            var parts = value[3..].Trim('(', ')').Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3 || !TryNumber(parts[0], out var hue) ||
                !TryPercent(parts[1], out var sat) || !TryPercent(parts[2], out var light)) return false;

            (r, g, b) = HslToRgb(hue, sat, light);
        }
        else
        {
            return false;
        }

        lum = 0.2126d * Srgb(r / 255d) + 0.7152d * Srgb(g / 255d) + 0.0722d * Srgb(b / 255d);
        return true;
    }

    private static double Srgb(double channel) =>
        channel <= 0.03928d ? channel / 12.92d : Math.Pow((channel + 0.055d) / 1.055d, 2.4d);

    private static bool TryHex(string body, out int packed)
    {
        packed = 0;
        if (body.Length == 3)
            body = string.Concat(body[0], body[0], body[1], body[1], body[2], body[2]);

        return body.Length == 6 &&
               int.TryParse(body, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out packed);
    }

    private static bool TryNumber(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    private static bool TryPercent(string text, out double value)
    {
        value = 0;
        if (!text.EndsWith('%')) return false;
        return double.TryParse(text[..^1], NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    private static (double R, double G, double B) HslToRgb(double h, double s, double l)
    {
        h = ((h % 360) + 360) % 360 / 360d;
        s /= 100d;
        l /= 100d;

        var chroma = (1d - Math.Abs(2d * l - 1d)) * s;
        var x = chroma * (1d - Math.Abs(h * 6d % 2d - 1d));
        var m = l - chroma / 2d;

        double r, g, b;
        if (h < 1d / 6d) (r, g, b) = (chroma, x, 0d);
        else if (h < 2d / 6d) (r, g, b) = (x, chroma, 0d);
        else if (h < 3d / 6d) (r, g, b) = (0d, chroma, x);
        else if (h < 4d / 6d) (r, g, b) = (0d, x, chroma);
        else if (h < 5d / 6d) (r, g, b) = (x, 0d, chroma);
        else (r, g, b) = (chroma, 0d, x);

        return ((r + m) * 255d, (g + m) * 255d, (b + m) * 255d);
    }
}
