using System.Globalization;
using System.Text;

namespace GNative.Core.Mime;

public static partial class HtmlText
{
    private static readonly string[] Latin1Entities =
    [
        "nbsp", "iexcl", "cent", "pound", "curren", "yen", "brvbar", "sect", "uml", "copy", "ordf", "laquo", "not", "shy", "reg",
        "macr", "deg", "plusmn", "sup2", "sup3", "acute", "micro", "para", "middot", "cedil", "sup1", "ordm", "raquo", "frac14",
        "frac12", "frac34", "iquest", "Agrave", "Aacute", "Acirc", "Atilde", "Auml", "Aring", "AElig", "Ccedil", "Egrave", "Eacute",
        "Ecirc", "Euml", "Igrave", "Iacute", "Icirc", "Iuml", "ETH", "Ntilde", "Ograve", "Oacute", "Ocirc", "Otilde", "Ouml", "times",
        "Oslash", "Ugrave", "Uacute", "Ucirc", "Uuml", "Yacute", "THORN", "szlig", "agrave", "aacute", "acirc", "atilde", "auml",
        "aring", "aelig", "ccedil", "egrave", "eacute", "ecirc", "euml", "igrave", "iacute", "icirc", "iuml", "eth", "ntilde", "ograve",
        "oacute", "ocirc", "otilde", "ouml", "divide", "oslash", "ugrave", "uacute", "ucirc", "uuml", "yacute", "thorn", "yuml",
    ];

    private static readonly Dictionary<string, int> OtherEntities = new(StringComparer.Ordinal)
    {
        ["quot"] = 0x22,
        ["amp"] = 0x26,
        ["apos"] = 0x27,
        ["lt"] = 0x3C,
        ["gt"] = 0x3E,
        ["OElig"] = 0x152,
        ["oelig"] = 0x153,
        ["Scaron"] = 0x160,
        ["scaron"] = 0x161,
        ["Yuml"] = 0x178,
        ["circ"] = 0x2C6,
        ["tilde"] = 0x2DC,
        ["ensp"] = 0x2002,
        ["emsp"] = 0x2003,
        ["thinsp"] = 0x2009,
        ["zwnj"] = 0x200C,
        ["zwj"] = 0x200D,
        ["lrm"] = 0x200E,
        ["rlm"] = 0x200F,
        ["ndash"] = 0x2013,
        ["mdash"] = 0x2014,
        ["lsquo"] = 0x2018,
        ["rsquo"] = 0x2019,
        ["sbquo"] = 0x201A,
        ["ldquo"] = 0x201C,
        ["rdquo"] = 0x201D,
        ["bdquo"] = 0x201E,
        ["dagger"] = 0x2020,
        ["Dagger"] = 0x2021,
        ["bull"] = 0x2022,
        ["hellip"] = 0x2026,
        ["permil"] = 0x2030,
        ["prime"] = 0x2032,
        ["Prime"] = 0x2033,
        ["lsaquo"] = 0x2039,
        ["rsaquo"] = 0x203A,
        ["euro"] = 0x20AC,
        ["trade"] = 0x2122,
        ["larr"] = 0x2190,
        ["uarr"] = 0x2191,
        ["rarr"] = 0x2192,
        ["darr"] = 0x2193,
        ["harr"] = 0x2194,
        ["minus"] = 0x2212,
        ["infin"] = 0x221E,
        ["ne"] = 0x2260,
        ["le"] = 0x2264,
        ["ge"] = 0x2265,
        ["hearts"] = 0x2665,
    };

    // MARK: - Escaping

    internal static int? NamedEntity(string name)
    {
        var index = Array.IndexOf(Latin1Entities, name);
        if (index >= 0)
        {
            return 0xA0 + index;
        }

        return OtherEntities.TryGetValue(name, out var code) ? code : null;
    }

    private static string? DecodeEntity(string body)
    {
        if (body.StartsWith('#'))
        {
            var number = body[1..];
            uint code;
            var ok = number.StartsWith('x') || number.StartsWith('X')
                ? uint.TryParse(number.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out code)
                : uint.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out code);
            if (!ok)
            {
                return null;
            }

            // Invalid references (surrogates, zero, beyond Unicode) become the replacement character.
            if (code == 0 || code > 0x10FFFF || !Rune.IsValid((int)code))
            {
                return "\uFFFD";
            }

            return char.ConvertFromUtf32((int)code);
        }

        return NamedEntity(body) is { } named ? char.ConvertFromUtf32(named) : null;
    }

    /// <summary>Gmail's <c>snippet</c> field arrives HTML-escaped (<c>We&amp;#39;re</c>): the text to show.</summary>
    public static string DecodeSnippet(string snippet)
    {
        ArgumentNullException.ThrowIfNull(snippet);
        return DecodeEntities(snippet);
    }

    /// <summary>Decodes HTML entities; unknown ones stay as they are.</summary>
    internal static string DecodeEntities(string text)
    {
        if (!text.Contains('&', StringComparison.Ordinal))
        {
            return text;
        }

        var output = new StringBuilder();
        var position = 0;
        while (true)
        {
            var at = text.IndexOf('&', position);
            if (at < 0)
            {
                break;
            }

            output.Append(text, position, at - position);
            var tailStart = at + 1;
            var window = Math.Min(33, text.Length - tailStart);
            var semicolon = window > 0 ? text.IndexOf(';', tailStart, window) : -1;
            if (semicolon >= 0 && DecodeEntity(text[tailStart..semicolon]) is { } decoded)
            {
                output.Append(decoded);
                position = semicolon + 1;
            }
            else
            {
                output.Append('&');
                position = tailStart;
            }
        }

        output.Append(text, position, text.Length - position);
        return output.ToString();
    }

    // MARK: - cid references
}
