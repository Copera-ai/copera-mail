using System.Globalization;

namespace GNative.Core.Web;

/// <summary>An sRGB colour, components 0...1.</summary>
internal readonly record struct RgbColor(double Red, double Green, double Blue)
{
    /// <summary>WCAG relative luminance.</summary>
    public double Luminance
    {
        get
        {
            static double Channel(double value) => value <= 0.03928 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
            return (0.2126 * Channel(Red)) + (0.7152 * Channel(Green)) + (0.0722 * Channel(Blue));
        }
    }

    public string Hex
    {
        get
        {
            static string Byte(double value) =>
                ((int)Math.Round(Math.Min(Math.Max(value, 0), 1) * 255, MidpointRounding.AwayFromZero)).ToString("x2", CultureInfo.InvariantCulture);
            return "#" + Byte(Red) + Byte(Green) + Byte(Blue);
        }
    }

    public double Lightness => Hsl.Lightness;

    private (double Hue, double Saturation, double Lightness) Hsl
    {
        get
        {
            var maximum = Math.Max(Red, Math.Max(Green, Blue));
            var minimum = Math.Min(Red, Math.Min(Green, Blue));
            var lightness = (maximum + minimum) / 2;
            var delta = maximum - minimum;
            if (delta <= 0)
            {
                return (0, 0, lightness);
            }

            var saturation = delta / (1 - Math.Abs((2 * lightness) - 1));
            double hue;
            if (maximum == Red)
            {
                hue = ((Green - Blue) / delta) % 6;
            }
            else if (maximum == Green)
            {
                hue = ((Blue - Red) / delta) + 2;
            }
            else
            {
                hue = ((Red - Green) / delta) + 4;
            }

            hue *= 60;
            if (hue < 0)
            {
                hue += 360;
            }

            return (hue, saturation, lightness);
        }
    }

    /// <summary>WCAG contrast ratio, 1...21.</summary>
    public static double Contrast(RgbColor first, RgbColor second)
    {
        var high = Math.Max(first.Luminance, second.Luminance);
        var low = Math.Min(first.Luminance, second.Luminance);
        return (high + 0.05) / (low + 0.05);
    }

    /// <summary>This colour at the given alpha over an opaque backdrop.</summary>
    public RgbColor Blended(double alpha, RgbColor backdrop) => new(
        (Red * alpha) + (backdrop.Red * (1 - alpha)),
        (Green * alpha) + (backdrop.Green * (1 - alpha)),
        (Blue * alpha) + (backdrop.Blue * (1 - alpha)));

    /// <summary>The same hue and saturation at another HSL lightness.</summary>
    public RgbColor WithLightness(double target)
    {
        var parts = Hsl;
        return FromHsl(parts.Hue, parts.Saturation, target);
    }

    public static RgbColor FromHsl(double hue, double saturation, double lightness)
    {
        var chroma = (1 - Math.Abs((2 * lightness) - 1)) * saturation;
        var sector = hue / 60;
        var secondary = chroma * (1 - Math.Abs((sector % 2) - 1));
        (double R, double G, double B) triple = ((int)sector % 6) switch
        {
            0 => (chroma, secondary, 0),
            1 => (secondary, chroma, 0),
            2 => (0, chroma, secondary),
            3 => (0, secondary, chroma),
            4 => (secondary, 0, chroma),
            _ => (chroma, 0, secondary),
        };
        var offset = lightness - (chroma / 2);
        return new RgbColor(triple.R + offset, triple.G + offset, triple.B + offset);
    }

    // MARK: OKLab (Bjorn Ottosson's matrices)

    /// <summary>OKLab coordinates.</summary>
    public (double Lightness, double A, double B) OkLab
    {
        get
        {
            static double Linear(double value) => value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
            var r = Linear(Red);
            var g = Linear(Green);
            var b = Linear(Blue);
            var l = Math.Cbrt((0.4122214708 * r) + (0.5363325363 * g) + (0.0514459929 * b));
            var m = Math.Cbrt((0.2119034982 * r) + (0.6806995451 * g) + (0.1073969566 * b));
            var s = Math.Cbrt((0.0883024619 * r) + (0.2817188376 * g) + (0.6299787005 * b));
            return (
                (0.2104542553 * l) + (0.7936177850 * m) - (0.0040720468 * s),
                (1.9779984951 * l) - (2.4285922050 * m) + (0.4505937099 * s),
                (0.0259040371 * l) + (0.7827717662 * m) - (0.8086757660 * s));
        }
    }

    public static RgbColor FromOkLab(double lightness, double a, double b)
    {
        static double Encode(double value)
        {
            var clamped = Math.Min(Math.Max(value, 0), 1);
            return clamped <= 0.0031308 ? 12.92 * clamped : (1.055 * Math.Pow(clamped, 1 / 2.4)) - 0.055;
        }

        var l = Math.Pow(lightness + (0.3963377774 * a) + (0.2158037573 * b), 3);
        var m = Math.Pow(lightness - (0.1055613458 * a) - (0.0638541728 * b), 3);
        var s = Math.Pow(lightness - (0.0894841775 * a) - (1.2914855480 * b), 3);
        return new RgbColor(
            Encode((4.0767416621 * l) - (3.3077115913 * m) + (0.2309699292 * s)),
            Encode((-1.2684380046 * l) + (2.6097574011 * m) - (0.3413193965 * s)),
            Encode((-0.0041960863 * l) - (0.7034186147 * m) + (1.7076147010 * s)));
    }

    public double Chroma
    {
        get
        {
            var lab = OkLab;
            return Math.Sqrt((lab.A * lab.A) + (lab.B * lab.B));
        }
    }

    /// <summary>The same hue with another OKLab lightness and chroma scaled by <paramref name="chromaScale"/>.</summary>
    public RgbColor Recoloured(double lightness, double chromaScale)
    {
        var lab = OkLab;
        return FromOkLab(lightness, lab.A * chromaScale, lab.B * chromaScale);
    }
}

internal enum ParsedColorKind
{
    Solid,

    /// <summary>transparent, inherit, currentcolor, none: the value of the parent shows through.</summary>
    Inherit,

    /// <summary>A colour with alpha below 1: it mixes with what is behind it.</summary>
    Translucent,

    /// <summary>Not understood (var(), color(), a keyword): the effective colour cannot be known.</summary>
    Unknown,
}

/// <summary>What a CSS colour value means for the repair.</summary>
internal readonly record struct ParsedColor(ParsedColorKind Kind, RgbColor Color = default, double Alpha = 1)
{
    public static ParsedColor Inherit => new(ParsedColorKind.Inherit);

    public static ParsedColor Unknown => new(ParsedColorKind.Unknown);

    public static ParsedColor Solid(RgbColor color) => new(ParsedColorKind.Solid, color);

    public static ParsedColor Translucent(RgbColor color, double alpha) => new(ParsedColorKind.Translucent, color, alpha);
}

internal static class CssColorParser
{
    private static readonly Dictionary<string, string> Named = new(StringComparer.Ordinal)
    {
        ["black"] = "000000",
        ["white"] = "ffffff",
        ["gray"] = "808080",
        ["grey"] = "808080",
        ["silver"] = "c0c0c0",
        ["red"] = "ff0000",
        ["maroon"] = "800000",
        ["yellow"] = "ffff00",
        ["olive"] = "808000",
        ["lime"] = "00ff00",
        ["green"] = "008000",
        ["aqua"] = "00ffff",
        ["cyan"] = "00ffff",
        ["teal"] = "008080",
        ["blue"] = "0000ff",
        ["navy"] = "000080",
        ["fuchsia"] = "ff00ff",
        ["magenta"] = "ff00ff",
        ["purple"] = "800080",
        ["orange"] = "ffa500",
        ["whitesmoke"] = "f5f5f5",
        ["lightgray"] = "d3d3d3",
        ["lightgrey"] = "d3d3d3",
        ["darkgray"] = "a9a9a9",
        ["darkgrey"] = "a9a9a9",
        ["dimgray"] = "696969",
        ["dimgrey"] = "696969",
        ["gainsboro"] = "dcdcdc",
        ["ghostwhite"] = "f8f8ff",
        ["snow"] = "fffafa",
        ["ivory"] = "fffff0",
        ["beige"] = "f5f5dc",
        ["darkblue"] = "00008b",
        ["darkgreen"] = "006400",
        ["darkred"] = "8b0000",
        ["slategray"] = "708090",
        ["slategrey"] = "708090",
    };

    /// <summary><c>null</c> when the token is not a colour at all (so the caller can look at the next token of a shorthand).</summary>
    public static ParsedColor? Parse(string token)
    {
        var text = WebText.TrimBlanks(token).ToLowerInvariant();
        switch (text)
        {
            case "transparent" or "inherit" or "currentcolor" or "initial" or "unset" or "none":
                return ParsedColor.Inherit;
        }

        if (text.StartsWith('#'))
        {
            return ParseHex(text[1..]);
        }

        if (text.StartsWith("rgb", StringComparison.Ordinal) || text.StartsWith("hsl", StringComparison.Ordinal))
        {
            return ParseFunction(text);
        }

        if (text.StartsWith("var(", StringComparison.Ordinal) || text.StartsWith("color(", StringComparison.Ordinal))
        {
            return ParsedColor.Unknown;
        }

        return Named.TryGetValue(text, out var hex) ? ParseHex(hex) : null;
    }

    private static ParsedColor ParseHex(string digits)
    {
        var hex = digits;
        if (hex.Length is 3 or 4)
        {
            hex = string.Concat(hex.Select(c => new string(c, 2)));
        }

        if (hex.Length is not (6 or 8) || !ulong.TryParse(hex, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value))
        {
            return ParsedColor.Unknown;
        }

        return hex.Length == 8 ? Paint(ColorOf(value >> 8), (value & 0xFF) / 255.0) : ParsedColor.Solid(ColorOf(value));
    }

    private static RgbColor ColorOf(ulong value) =>
        new(((value >> 16) & 0xFF) / 255.0, ((value >> 8) & 0xFF) / 255.0, (value & 0xFF) / 255.0);

    private static ParsedColor Paint(RgbColor color, double alpha) =>
        alpha >= 1 ? ParsedColor.Solid(color) : alpha <= 0 ? ParsedColor.Inherit : ParsedColor.Translucent(color, alpha);

    private static ParsedColor ParseFunction(string text)
    {
        var open = text.IndexOf('(', StringComparison.Ordinal);
        var close = text.LastIndexOf(')');
        if (open < 0 || close < 0 || open >= close)
        {
            return ParsedColor.Unknown;
        }

        var inner = text[(open + 1)..close];
        var parts = inner.Split([',', ' ', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is not (3 or 4))
        {
            return ParsedColor.Unknown;
        }

        var alpha = 1.0;
        if (parts.Length == 4)
        {
            alpha = PercentOrNumber(parts[3]) ?? 1;
        }

        if (text.StartsWith("hsl", StringComparison.Ordinal))
        {
            return ParseHsl(parts, alpha);
        }

        var channels = new double[3];
        for (var index = 0; index < 3; index++)
        {
            var part = parts[index];
            if (part.EndsWith('%') && WebText.ParseDouble(part[..^1]) is { } percent)
            {
                channels[index] = Math.Min(Math.Max(percent / 100, 0), 1);
            }
            else if (WebText.ParseDouble(part) is { } number)
            {
                channels[index] = Math.Min(Math.Max(number / 255, 0), 1);
            }
            else
            {
                return ParsedColor.Unknown;
            }
        }

        return Paint(new RgbColor(channels[0], channels[1], channels[2]), alpha);
    }

    private static double? PercentOrNumber(string part) =>
        part.EndsWith('%') ? WebText.ParseDouble(part[..^1]) / 100 : WebText.ParseDouble(part);

    private static ParsedColor ParseHsl(string[] parts, double alpha)
    {
        var hueText = parts[0].Replace("deg", string.Empty, StringComparison.Ordinal);
        if (WebText.ParseDouble(hueText) is not { } hue || PercentOrNumber(parts[1]) is not { } saturation
            || PercentOrNumber(parts[2]) is not { } lightness)
        {
            return ParsedColor.Unknown;
        }

        var normalised = ((hue % 360) + 360) % 360;
        return Paint(
            RgbColor.FromHsl(normalised, Math.Min(Math.Max(saturation, 0), 1), Math.Min(Math.Max(lightness, 0), 1)), alpha);
    }
}
