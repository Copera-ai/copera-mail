using System.Text;
using System.Text.RegularExpressions;

namespace GNative.Core.Web;

/// <summary>What the message set for itself; read by the theme choice.</summary>
internal readonly record struct DesignSignals(int LightBackgrounds = 0, int ExplicitColours = 0, bool StyleSheetColours = false)
{
    /// <summary>Heavily designed: a branded light layout or lots of explicit colour.</summary>
    public bool IsHeavilyDesigned => LightBackgrounds > 0 || StyleSheetColours || ExplicitColours >= 10;
}

/// <summary>
/// Makes the message's own text colours readable on the background they end up on. Page JavaScript is off in the message
/// view, so this is a single static pass over the HTML: it tracks the effective background of each start tag the way the
/// cascade would for inline styles and legacy attributes, and rewrites any text colour whose WCAG contrast is below 4.5
/// (3 for large or bold text), keeping the hue and moving the lightness. Rules in a style sheet are not rewritten here; the
/// runtime pass (<see cref="MessageContrastScript"/>) covers them once the real cascade is known.
/// </summary>
internal static partial class ContrastRepair
{
    public const int ElementCap = 5000;

    private static readonly HashSet<string> VoidTags = new(StringComparer.Ordinal)
    {
        "br", "img", "hr", "input", "meta", "link", "col", "area", "base", "wbr", "source", "track", "embed", "param",
    };

    private static readonly HashSet<string> BoldTags = new(StringComparer.Ordinal) { "b", "strong", "th", "h1", "h2", "h3", "h4", "h5", "h6" };
    private static readonly HashSet<string> LightSurfaceTags = new(StringComparer.Ordinal) { "table", "tr", "td", "th", "div", "center", "body" };

    [GeneratedRegex("<(/?)([a-zA-Z][a-zA-Z0-9]*)((?:\"[^\"]*\"|'[^']*'|[^>\"'])*)>", RegexOptions.CultureInvariant, WebText.RegexTimeoutMs)]
    private static partial Regex TagPattern();

    [GeneratedRegex(@"<style\b[^>]*>(.*?)</style\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant, WebText.RegexTimeoutMs)]
    private static partial Regex StyleBlocks();

    [GeneratedRegex(@"\shidden[\s>/=]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, WebText.RegexTimeoutMs)]
    private static partial Regex HiddenAttribute();

    private sealed record StackEntry(string Name, RgbColor? Background, RgbColor Color);

    private struct TagFacts
    {
        public ParsedColor? Background;
        public ParsedColor? TextColor;
        public bool IsHidden;
        public bool IsLargeText;
    }

    /// <param name="html">The HTML to repair.</param>
    /// <param name="pageBackground">What shows behind the message where it sets no background.</param>
    /// <param name="pageText">The text colour of the message where it sets none.</param>
    public static (string Html, DesignSignals Signals) Repair(string html, RgbColor pageBackground, RgbColor pageText)
    {
        var signals = new DesignSignals { StyleSheetColours = StyleSheetSetsColours(html) };
        var stack = new List<StackEntry> { new(string.Empty, pageBackground, pageText) };
        var output = new StringBuilder(html.Length + 256);
        var cursor = 0;
        var processed = 0;
        foreach (Match match in TagPattern().Matches(html))
        {
            if (processed >= ElementCap)
            {
                break;
            }

            output.Append(html, cursor, match.Index - cursor);
            cursor = match.Index + match.Length;
            var tag = match.Value;
            var name = match.Groups[2].Value.ToLowerInvariant();
            if (match.Groups[1].Length > 0)
            {
                PopStack(stack, name);
                output.Append(tag);
            }
            else if (VoidTags.Contains(name) || tag.EndsWith("/>", StringComparison.Ordinal))
            {
                output.Append(tag);
            }
            else
            {
                processed++;
                output.Append(Open(tag, name, stack, ref signals));
            }
        }

        output.Append(html, cursor, html.Length - cursor);
        return (output.ToString(), signals);
    }

    private static void PopStack(List<StackEntry> stack, string name)
    {
        var index = stack.FindLastIndex(entry => entry.Name == name);
        if (index > 0)
        {
            stack.RemoveRange(index, stack.Count - index);
        }
    }

    private static string Open(string tag, string name, List<StackEntry> stack, ref DesignSignals signals)
    {
        var parent = stack[^1];

        // Most tags carry no colour at all: skip the attribute reads for them.
        var lowered = tag.ToLowerInvariant();
        if (!lowered.Contains("color", StringComparison.Ordinal) && !lowered.Contains("background", StringComparison.Ordinal))
        {
            stack.Add(new StackEntry(name, parent.Background, parent.Color));
            return tag;
        }

        var facts = ReadFacts(tag, name);
        var background = parent.Background;
        switch (facts.Background)
        {
            case { Kind: ParsedColorKind.Solid } solid:
                background = solid.Color;
                if (solid.Color.Luminance > 0.5 && LightSurfaceTags.Contains(name))
                {
                    signals = signals with { LightBackgrounds = signals.LightBackgrounds + 1 };
                }

                break;
            case { Kind: ParsedColorKind.Translucent } translucent:
                background = parent.Background is { } under ? translucent.Color.Blended(translucent.Alpha, under) : null;
                break;
            case { Kind: ParsedColorKind.Unknown }:
                background = null;
                break;
        }

        var color = parent.Color;
        var result = tag;
        var textIsKnown = true;
        switch (facts.TextColor)
        {
            case { Kind: ParsedColorKind.Solid } own:
                color = own.Color;
                signals = signals with { ExplicitColours = signals.ExplicitColours + 1 };
                break;
            case { Kind: ParsedColorKind.Translucent } own:
                signals = signals with { ExplicitColours = signals.ExplicitColours + 1 };
                if (background is { } behind)
                {
                    color = own.Color.Blended(own.Alpha, behind);
                }
                else
                {
                    textIsKnown = false;
                }

                break;
            case { Kind: ParsedColorKind.Unknown }:
                textIsKnown = false;
                break;
        }

        var hasOwnBackground = facts.Background is { } explicitBackground && explicitBackground.Kind != ParsedColorKind.Inherit;
        var setsColour = facts.TextColor is { } explicitText && explicitText.Kind != ParsedColorKind.Inherit;
        if (!facts.IsHidden && textIsKnown && background is { } surface && (setsColour || hasOwnBackground))
        {
            var required = facts.IsLargeText ? 3.0 : 4.5;
            if (RgbColor.Contrast(color, surface) < required)
            {
                // Repair aims higher than the threshold so the text reads comfortably, not just barely.
                color = Adjusted(color, surface, facts.IsLargeText ? 4.5 : 7);
                result = SettingColor(color, tag, name);
            }
        }

        stack.Add(new StackEntry(name, background, color));
        return result;
    }

    /// <summary>The colour's own hue with the lightness moved, as little as possible, until the contrast passes.</summary>
    public static RgbColor Adjusted(RgbColor color, RgbColor background, double required)
    {
        var white = new RgbColor(1, 1, 1);
        var black = new RgbColor(0, 0, 0);
        var towardWhite = RgbColor.Contrast(white, background) >= RgbColor.Contrast(black, background);
        double extreme = towardWhite ? 1 : 0;

        // A little above the threshold so that rounding to 8-bit channels cannot drop it back under.
        var target = required + 0.1;
        if (RgbColor.Contrast(color.WithLightness(extreme), background) < target)
        {
            return towardWhite ? white : black;
        }

        var passing = extreme;
        var failing = color.Lightness;
        for (var step = 0; step < 20; step++)
        {
            var middle = (passing + failing) / 2;
            if (RgbColor.Contrast(color.WithLightness(middle), background) >= target)
            {
                passing = middle;
            }
            else
            {
                failing = middle;
            }
        }

        return color.WithLightness(passing);
    }

    private static TagFacts ReadFacts(string tag, string name)
    {
        var facts = new TagFacts();
        var style = HtmlAttributes.Value("style", tag) is { } raw ? HtmlAttributes.DecodeEntities(raw) : string.Empty;
        var declarations = new StyleDeclarations(style);
        if (declarations["background-color"] is { } backgroundColor)
        {
            facts.Background = CssColorParser.Parse(backgroundColor) ?? ParsedColor.Unknown;
        }
        else if (declarations["background"] is { } shorthand)
        {
            facts.Background = BackgroundColorToken(shorthand) is { } token ? CssColorParser.Parse(token) ?? ParsedColor.Unknown : ParsedColor.Unknown;
        }
        else if (HtmlAttributes.Value("bgcolor", tag) is { } attribute)
        {
            facts.Background = CssColorParser.Parse(attribute) ?? ParsedColor.Unknown;
        }

        if (HtmlAttributes.Value("background", tag) is not null || (declarations["background-image"] is { } image && image != "none"))
        {
            facts.Background = ParsedColor.Unknown;
        }

        if (declarations["color"] is { } colorValue)
        {
            facts.TextColor = CssColorParser.Parse(colorValue) ?? ParsedColor.Unknown;
        }
        else if (name == "font" && HtmlAttributes.Value("color", tag) is { } fontColor)
        {
            facts.TextColor = CssColorParser.Parse(fontColor) ?? ParsedColor.Unknown;
        }

        var hiddenByStyle = declarations["display"] == "none" || declarations["visibility"] == "hidden";
        facts.IsHidden = hiddenByStyle || HiddenAttribute().IsMatch(tag);
        facts.IsLargeText = IsLarge(declarations, name);
        return facts;
    }

    /// <summary>The colour token of a background shorthand; <c>null</c> when it paints an image or gradient.</summary>
    private static string? BackgroundColorToken(string shorthand)
    {
        if (shorthand.Contains("url(", StringComparison.Ordinal) || shorthand.Contains("gradient", StringComparison.Ordinal))
        {
            return null;
        }

        var tokens = shorthand.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return tokens.FirstOrDefault(token => CssColorParser.Parse(token) is not null) ?? "transparent";
    }

    private static bool IsLarge(StyleDeclarations declarations, string name)
    {
        var weight = declarations["font-weight"] ?? string.Empty;
        var isBold = BoldTags.Contains(name) || weight is "bold" or "bolder"
            || (int.TryParse(weight, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var number) && number >= 600);
        if (declarations["font-size"] is not { } size || Pixels(size) is not { } pixelSize)
        {
            return false;
        }

        return pixelSize >= 24 || (isBold && pixelSize >= 18.66);
    }

    private static double? Pixels(string value)
    {
        if (value.EndsWith("px", StringComparison.Ordinal))
        {
            return WebText.ParseDouble(value[..^2]);
        }

        if (value.EndsWith("pt", StringComparison.Ordinal))
        {
            return WebText.ParseDouble(value[..^2]) * 4 / 3;
        }

        return null;
    }

    /// <summary>Sets the repaired colour inline with !important, so that a style sheet rule (even an important one) cannot win.</summary>
    private static string SettingColor(RgbColor color, string tag, string name)
    {
        var result = tag;
        if (name == "font" && HtmlAttributes.Value("color", result) is not null)
        {
            result = HtmlAttributes.Setting("color", color.Hex, result);
        }

        var kept = new List<string>();
        if (HtmlAttributes.Value("style", result) is { } style)
        {
            foreach (var declaration in HtmlAttributes.DecodeEntities(style).Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var colon = declaration.IndexOf(':', StringComparison.Ordinal);
                if (colon < 0 || !WebText.TrimBlanks(declaration[..colon]).Equals("color", StringComparison.OrdinalIgnoreCase))
                {
                    kept.Add(declaration);
                }
            }
        }

        kept.Add($"color:{color.Hex} !important");
        return HtmlAttributes.Setting("style", string.Join(';', kept), result);
    }

    private static bool StyleSheetSetsColours(string html)
    {
        foreach (Match match in StyleBlocks().Matches(html))
        {
            var sheet = match.Groups[1].Value.ToLowerInvariant();
            if (sheet.Contains("color:", StringComparison.Ordinal) || sheet.Contains("background:", StringComparison.Ordinal)
                || sheet.Contains("background-color:", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}

/// <summary>The declarations of an inline style attribute, lowercased, the last one of a name winning.</summary>
internal sealed class StyleDeclarations
{
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

    public StyleDeclarations(string style)
    {
        foreach (var declaration in style.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var colon = declaration.IndexOf(':', StringComparison.Ordinal);
            if (colon < 0)
            {
                continue;
            }

            var name = WebText.TrimBlanks(declaration[..colon]).ToLowerInvariant();
            var value = WebText.TrimBlanks(declaration[(colon + 1)..]).ToLowerInvariant();
            var important = value.IndexOf("!important", StringComparison.Ordinal);
            if (important >= 0)
            {
                value = value.Remove(important, "!important".Length);
            }

            _values[name] = WebText.TrimBlanks(value);
        }
    }

    public string? this[string name] => _values.GetValueOrDefault(name);
}
