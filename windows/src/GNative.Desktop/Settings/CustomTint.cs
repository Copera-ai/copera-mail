using GNative.Desktop.Design;

namespace GNative.Desktop.Settings;

/// <summary>
/// Custom account colour: derives the dark and light variants from one picked colour by moving its OKLCH lightness until both variants
/// pass <see cref="AccountContrast"/> (ported from AccountPalette.swift and ColorMath.swift).
/// </summary>
public static class CustomTint
{
    public static AccountTint? Derive(string hex)
    {
        ArgumentNullException.ThrowIfNull(hex);
        if (!GnRgb.TryParse(hex, out var colour))
        {
            return null;
        }

        return new AccountTint(Fit(colour, GnTheme.Dark).Hex, Fit(colour, GnTheme.Light).Hex);
    }

    /// <summary>Moves lightness (OKLCH, same hue and chroma) the shortest distance that satisfies both ratios.</summary>
    internal static GnRgb Fit(GnRgb colour, GnTheme theme)
    {
        var surface = GnToken.BgSurface.Rgb(theme);
        var onAcc = GnToken.OnAcc.Rgb(theme);
        var start = ToOklch(colour);
        const double step = 0.002;
        for (var index = 0; index <= 500; index++)
        {
            foreach (var direction in new[] { 1.0, -1.0 })
            {
                var lightness = start.L + (direction * step * index);
                if (lightness <= 0 || lightness >= 1)
                {
                    continue;
                }

                var candidate = FromOklch(lightness, start.C, start.H);
                if (candidate.Contrast(surface) >= AccountContrast.ObjectMinimum && candidate.Contrast(onAcc) >= AccountContrast.TextMinimum)
                {
                    return candidate;
                }
            }
        }

        return colour;
    }

    internal static (double L, double C, double H) ToOklch(GnRgb colour)
    {
        var lr = Linear(colour.R / 255.0);
        var lg = Linear(colour.G / 255.0);
        var lb = Linear(colour.B / 255.0);
        var l = Math.Cbrt((0.4122214708 * lr) + (0.5363325363 * lg) + (0.0514459929 * lb));
        var m = Math.Cbrt((0.2119034982 * lr) + (0.6806995451 * lg) + (0.1073969566 * lb));
        var s = Math.Cbrt((0.0883024619 * lr) + (0.2817188376 * lg) + (0.6299787005 * lb));
        var lightness = (0.2104542553 * l) + (0.7936177850 * m) - (0.0040720468 * s);
        var a = (1.9779984951 * l) - (2.4285922050 * m) + (0.4505937099 * s);
        var b = (0.0259040371 * l) + (0.7827717662 * m) - (0.8086757660 * s);
        return (lightness, Math.Sqrt((a * a) + (b * b)), Math.Atan2(b, a));
    }

    /// <summary>Builds a colour from OKLCH; out-of-gamut values lose chroma until they fit.</summary>
    internal static GnRgb FromOklch(double lightness, double chroma, double hue)
    {
        for (var attempt = 0; attempt < 48; attempt++)
        {
            var a = chroma * Math.Cos(hue);
            var b = chroma * Math.Sin(hue);
            var l = Math.Pow(lightness + (0.3963377774 * a) + (0.2158037573 * b), 3);
            var m = Math.Pow(lightness - (0.1055613458 * a) - (0.0638541728 * b), 3);
            var s = Math.Pow(lightness - (0.0894841775 * a) - (1.2914855480 * b), 3);
            var red = (4.0767416621 * l) - (3.3077115913 * m) + (0.2309699292 * s);
            var green = (-1.2684380046 * l) + (2.6097574011 * m) - (0.3413193965 * s);
            var blue = (-0.0041960863 * l) - (0.7034186147 * m) + (1.7076147010 * s);
            if ((InGamut(red) && InGamut(green) && InGamut(blue)) || chroma < 0.0005)
            {
                return new GnRgb(Byte(Encode(Clamp(red))), Byte(Encode(Clamp(green))), Byte(Encode(Clamp(blue))));
            }

            chroma *= 0.93;
        }

        return new GnRgb(128, 128, 128);
    }

    private static bool InGamut(double value) => value is >= -0.0001 and <= 1.0001;

    private static double Clamp(double value) => Math.Min(Math.Max(value, 0), 1);

    private static double Linear(double c) => c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);

    private static double Encode(double c) => c <= 0.0031308 ? 12.92 * c : (1.055 * Math.Pow(c, 1 / 2.4)) - 0.055;

    private static byte Byte(double value) => (byte)Math.Round(Clamp(value) * 255, MidpointRounding.AwayFromZero);
}
