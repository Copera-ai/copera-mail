using System.Text.RegularExpressions;

namespace GNative.Core.Web;

/// <summary>
/// True dark adaptation of a light mail, in one static pass (page JavaScript is off in the message view): light, low-chroma
/// backgrounds become near-black, dark low-chroma text becomes light, light borders become subtle, and saturated brand
/// colours (buttons, links) keep their hue and chroma. Images are never touched. The contrast repair runs afterwards and
/// adjusts the lightness of anything that still reads badly (a light brand button keeps dark text, say). A mail that already
/// ships dark styles (a dark outer background or a prefers-color-scheme: dark rule) passes through.
/// </summary>
internal static partial class DarkAdaptation
{
    private enum Role
    {
        Background,
        Text,
        Border,
    }

    private static readonly HashSet<string> SurfaceTags = new(StringComparer.Ordinal)
    {
        "table", "tr", "td", "th", "div", "center", "body", "section",
    };

    internal static RgbColor DefaultPage { get; } = new(0x16 / 255.0, 0x18 / 255.0, 0x1D / 255.0);

    [GeneratedRegex(
        "(?<![\\w-])(background(?:-color)?|color|border(?:-[a-z]+)*|outline(?:-color)?)\\s*:\\s*[^;{}\"]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, WebText.RegexTimeoutMs)]
    private static partial Regex Declaration();

    [GeneratedRegex(@"#[0-9a-fA-F]{3,8}\b|(?:rgba?|hsla?)\([^)]*\)|\b(?:[a-zA-Z]{3,})\b", RegexOptions.CultureInvariant, WebText.RegexTimeoutMs)]
    private static partial Regex ColourToken();

    [GeneratedRegex(@"(<style\b[^>]*>)(.*?)(</style\s*>)", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant, WebText.RegexTimeoutMs)]
    private static partial Regex StyleBlock();

    [GeneratedRegex("<[a-zA-Z][a-zA-Z0-9]*(?:\"[^\"]*\"|'[^']*'|[^>\"'])*>", RegexOptions.CultureInvariant, WebText.RegexTimeoutMs)]
    private static partial Regex StartTag();

    [GeneratedRegex(@"prefers-color-scheme\s*:\s*dark", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, WebText.RegexTimeoutMs)]
    private static partial Regex DarkMediaQuery();

    /// <param name="html">The HTML to adapt.</param>
    /// <param name="pageBackground">What the message sits on; style-sheet link and accent colours are lightened to read on it.</param>
    public static string Adapt(string html, RgbColor? pageBackground = null)
    {
        var page = pageBackground ?? DefaultPage;
        if (ShipsDarkStyles(html) || IsAlreadyDark(html))
        {
            return html;
        }

        var result = HtmlAttributes.Replace(StyleBlock(), html, match =>
            match.Groups[1].Value + MapDeclarations(match.Groups[2].Value, page) + match.Groups[3].Value);
        return HtmlAttributes.Replace(StartTag(), result, tag => AdaptTag(tag, page));
    }

    // MARK: Detection

    internal static bool ShipsDarkStyles(string html) => DarkMediaQuery().IsMatch(html);

    /// <summary>The first surface that sets a background (document order, outermost first) is dark.</summary>
    internal static bool IsAlreadyDark(string html)
    {
        foreach (Match match in StartTag().Matches(html))
        {
            var tag = match.Value;
            var name = new string(tag.Skip(1).TakeWhile(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
            if (!SurfaceTags.Contains(name) || OwnBackground(tag) is not { } paint)
            {
                continue;
            }

            if (paint.Kind == ParsedColorKind.Solid)
            {
                return paint.Color.OkLab.Lightness < 0.4;
            }
        }

        return false;
    }

    private static ParsedColor? OwnBackground(string tag)
    {
        if (HtmlAttributes.Value("style", tag) is { } rawStyle)
        {
            var style = HtmlAttributes.DecodeEntities(rawStyle);
            var match = Declaration().Matches(style).FirstOrDefault(
                candidate => candidate.Value.StartsWith("background", StringComparison.OrdinalIgnoreCase));
            if (match is not null && match.Value.IndexOf(':', StringComparison.Ordinal) is var colon and >= 0)
            {
                var value = WebText.TrimBlanks(match.Value[(colon + 1)..]);
                foreach (var token in value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (CssColorParser.Parse(token) is { } parsed && parsed.Kind != ParsedColorKind.Inherit)
                    {
                        return parsed;
                    }
                }
            }
        }

        if (HtmlAttributes.Value("bgcolor", tag) is { } attribute && CssColorParser.Parse(attribute) is { } fromAttribute
            && fromAttribute.Kind != ParsedColorKind.Inherit)
        {
            return fromAttribute;
        }

        return null;
    }

    // MARK: Rewriting

    private static string AdaptTag(string tag, RgbColor page)
    {
        var result = tag;
        var lowered = tag.ToLowerInvariant();
        if (!lowered.Contains("color", StringComparison.Ordinal) && !lowered.Contains("background", StringComparison.Ordinal)
            && !lowered.Contains("border", StringComparison.Ordinal))
        {
            return tag;
        }

        if (HtmlAttributes.Value("style", result) is { } style)
        {
            var decoded = HtmlAttributes.DecodeEntities(style);
            var mapped = MapDeclarations(decoded, page);
            if (mapped != decoded)
            {
                result = HtmlAttributes.Setting("style", mapped, result);
            }
        }

        foreach (var (attribute, role) in new[] { ("bgcolor", Role.Background), ("bordercolor", Role.Border) })
        {
            if (HtmlAttributes.Value(attribute, result) is { } value && MapColour(value, role, page) is { } mapped)
            {
                result = HtmlAttributes.Setting(attribute, mapped, result);
            }
        }

        if (lowered.StartsWith("<font", StringComparison.Ordinal) && HtmlAttributes.Value("color", result) is { } fontColor
            && MapColour(fontColor, Role.Text, page) is { } mappedFont)
        {
            result = HtmlAttributes.Setting("color", mappedFont, result);
        }

        return result;
    }

    /// <summary>Rewrites the colours of every colour-bearing declaration in a style attribute or style sheet text.</summary>
    private static string MapDeclarations(string text, RgbColor page) =>
        HtmlAttributes.Replace(Declaration(), text, match =>
        {
            var colon = match.IndexOf(':', StringComparison.Ordinal);
            if (colon < 0)
            {
                return null;
            }

            var name = WebText.TrimBlanks(match[..colon]).ToLowerInvariant();
            var value = match[(colon + 1)..];
            if (value.Contains("url(", StringComparison.Ordinal) || value.Contains("gradient", StringComparison.Ordinal)
                || value.Contains("var(", StringComparison.Ordinal))
            {
                return null;
            }

            var role = name == "color" ? Role.Text : name.StartsWith("background", StringComparison.Ordinal) ? Role.Background : Role.Border;
            return match[..(colon + 1)] + MapValue(value, role, page);
        });

    private static string MapValue(string value, Role role, RgbColor page) =>
        HtmlAttributes.Replace(ColourToken(), value, token => MapColour(token, role, page));

    /// <summary><c>null</c> keeps the token as written (not a colour, a background with alpha, or a colour that needs no change).</summary>
    private static string? MapColour(string token, Role role, RgbColor page)
    {
        if (CssColorParser.Parse(token) is not { } parsed)
        {
            return null;
        }

        switch (parsed.Kind)
        {
            case ParsedColorKind.Solid:
                return MapSolid(parsed.Color, role, page)?.Hex;
            case ParsedColorKind.Translucent when role == Role.Text:
                {
                    // Text like rgba(0, 0, 0, 0.87): the colour is adapted, the alpha stays.
                    if (MapSolid(parsed.Color, role, page) is not { } mapped)
                    {
                        return null;
                    }

                    static string Byte(double value) =>
                        ((int)Math.Round(value * 255, MidpointRounding.AwayFromZero)).ToString(System.Globalization.CultureInfo.InvariantCulture);
                    return $"rgba({Byte(mapped.Red)}, {Byte(mapped.Green)}, {Byte(mapped.Blue)}, {WebText.Fixed2(parsed.Alpha)})";
                }

            default:
                return null;
        }
    }

    private static RgbColor? MapSolid(RgbColor colour, Role role, RgbColor page)
    {
        var lab = colour.OkLab;
        var chroma = colour.Chroma;
        switch (role)
        {
            case Role.Background when lab.Lightness > 0.6 && chroma < 0.1:
                return colour.Recoloured(0.18 + ((1 - lab.Lightness) * 0.35), 0.5);
            case Role.Text when lab.Lightness < 0.6 && chroma < 0.08:
                return colour.Recoloured(0.93 - (lab.Lightness * 0.33), 1);
            case Role.Border when lab.Lightness > 0.6 && chroma < 0.1:
                return colour.Recoloured(0.30 + ((1 - lab.Lightness) * 0.1), 0.5);
            case Role.Text when lab.Lightness >= 0.6 || chroma >= 0.08:
                // Saturated accents (links, brand text) keep hue and chroma; only the lightness moves, as needed to read on the page.
                return RgbColor.Contrast(colour, page) < 7 ? ContrastRepair.Adjusted(colour, page, 7) : null;
            default:
                return null;
        }
    }
}
