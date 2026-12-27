using System.Globalization;
using System.Text;

namespace GNative.Core.Preferences;

/// <summary>Hex colours as the custom Thread colour editor takes them.</summary>
public static class HexColor
{
    /// <summary><c>#RRGGBB</c> in upper case from <c>RRGGBB</c>, <c>#RRGGBB</c>, <c>RGB</c> or <c>#RGB</c>; null for anything else.</summary>
    public static string? Normalize(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var digits = text.Trim();
        if (digits.StartsWith('#'))
        {
            digits = digits[1..];
        }

        if (!digits.All(char.IsAsciiHexDigit))
        {
            return null;
        }

        if (digits.Length == 3)
        {
            digits = string.Concat(digits.Select(character => new string(character, 2)));
        }

        return digits.Length == 6 ? "#" + digits.ToUpperInvariant() : null;
    }

    public static bool IsValid(string text) => Normalize(text) is not null;

    /// <summary>
    /// The colour of a hue (degrees, 0 to 360) on the picker's strip: fixed saturation and brightness so the strip reads as one family.
    /// </summary>
    public static string FromHue(double degrees, double saturation = 0.62, double brightness = 0.86)
    {
        var hue = (((degrees % 360) + 360) % 360) / 60;
        var chroma = brightness * saturation;
        var x = chroma * (1 - Math.Abs((hue % 2) - 1));
        var (red, green, blue) = (int)hue switch
        {
            0 => (chroma, x, 0.0),
            1 => (x, chroma, 0.0),
            2 => (0.0, chroma, x),
            3 => (0.0, x, chroma),
            4 => (x, 0.0, chroma),
            _ => (chroma, 0.0, x),
        };
        var shift = brightness - chroma;

        static int Byte(double value) => (int)Math.Round(value * 255, MidpointRounding.AwayFromZero);
        return string.Create(CultureInfo.InvariantCulture, $"#{Byte(red + shift):X2}{Byte(green + shift):X2}{Byte(blue + shift):X2}");
    }

    /// <summary>The hue of a hex colour in degrees (0 to 360), for placing the picker's handle.</summary>
    public static double? Hue(string hex)
    {
        ArgumentNullException.ThrowIfNull(hex);
        if (Normalize(hex) is not { } normal)
        {
            return null;
        }

        var value = uint.Parse(normal.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        var red = ((value >> 16) & 0xFF) / 255.0;
        var green = ((value >> 8) & 0xFF) / 255.0;
        var blue = (value & 0xFF) / 255.0;
        var high = Math.Max(red, Math.Max(green, blue));
        var delta = high - Math.Min(red, Math.Min(green, blue));
        if (delta <= 0)
        {
            return 0;
        }

        double sector;
        if (high == red)
        {
            sector = ((green - blue) / delta) % 6;
        }
        else if (high == green)
        {
            sector = ((blue - red) / delta) + 2;
        }
        else
        {
            sector = ((red - green) / delta) + 4;
        }

        var degrees = sector * 60;
        return degrees < 0 ? degrees + 360 : degrees;
    }
}

/// <summary>Sizes as Settings prints them ("0.9 GB", "340 MB"): decimal units, one decimal for GB.</summary>
public static class ByteText
{
    public static string Text(long bytes)
    {
        var value = (double)Math.Max(bytes, 0);
        if (value >= 1_000_000_000)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{Math.Round(value / 1_000_000_000, 1, MidpointRounding.ToEven):F1} GB");
        }

        if (value >= 1_000_000)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{Math.Round(value / 1_000_000, 0, MidpointRounding.ToEven):F0} MB");
        }

        if (value >= 1_000)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{Math.Round(value / 1_000, 0, MidpointRounding.ToEven):F0} KB");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{(long)value} B");
    }

    /// <summary>Each part's share of the total, in 0 to 1; all zero gives all zero.</summary>
    public static IReadOnlyList<double> Shares(IReadOnlyList<long> parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        var total = parts.Sum();
        return total > 0 ? [.. parts.Select(part => (double)part / total)] : [.. parts.Select(_ => 0.0)];
    }
}
