using System.Text;

namespace GNative.Core.Mime;

/// <summary>
/// Cleans the HTML of a message that goes inside a reply or forward quote: a whitelist of tags, attributes, URL schemes and CSS
/// properties. The result is a fragment (no <c>html/head/body</c>), balanced and idempotent. Nothing that executes survives
/// (scripts, handlers, <c>url()</c> in styles, forms, frames); images keep <c>http(s)</c>, <c>cid:</c> and raster <c>data:</c> sources,
/// as the original message had them.
/// </summary>
public static class QuotedHtmlSanitizer
{
    /// <summary>Beyond this size the quote falls back to plain text (a 20 MB newsletter must not freeze the editor).</summary>
    public const int MaxHtmlBytes = 1 << 20;

    internal const int FallbackTextBytes = 64 << 10;

    private static readonly HashSet<string> AllowedTags = new(StringComparer.Ordinal)
    {
        "a", "abbr", "acronym", "article", "aside", "b", "bdi", "bdo", "big", "blockquote", "br", "caption", "center", "cite", "code",
        "col", "colgroup", "data", "dd", "del", "details", "dfn", "div", "dl", "dt", "em", "figcaption", "figure", "font", "footer",
        "h1", "h2", "h3", "h4", "h5", "h6", "header", "hgroup", "hr", "i", "img", "ins", "kbd", "li", "map", "mark", "nav", "ol", "p",
        "pre", "q", "rp", "rt", "rtc", "ruby", "s", "samp", "small", "span", "strike", "strong", "sub", "summary", "sup", "table",
        "tbody", "td", "tfoot", "th", "thead", "time", "tr", "tt", "u", "ul", "var", "wbr",
    };

    private static readonly HashSet<string> DroppedWithContent = new(StringComparer.Ordinal)
    {
        "script", "style", "head", "title", "template", "svg", "math", "iframe", "object", "embed", "noscript",
    };

    private static readonly HashSet<string> VoidTags = new(StringComparer.Ordinal) { "br", "hr", "img", "col", "wbr", "area" };

    private static readonly HashSet<string> AllowedAttributes = new(StringComparer.Ordinal)
    {
        "style", "class", "dir", "lang", "title", "align", "valign", "bgcolor", "width", "height", "border", "cellpadding",
        "cellspacing", "colspan", "rowspan", "nowrap", "color", "face", "size",
    };

    private static readonly HashSet<string> AllowedSchemes = new(StringComparer.Ordinal) { "http", "https", "mailto", "tel", "cid" };

    private static readonly HashSet<string> RasterTypes = new(StringComparer.Ordinal) { "png", "jpeg", "jpg", "gif", "webp", "bmp" };

    private static readonly string[] AllowedStyleProperties =
    [
        "color", "background", "background-color", "font", "letter-spacing", "line-height", "text-", "vertical-align", "white-space",
        "word-", "direction", "unicode-bidi", "margin", "padding", "border", "width", "height", "max-", "min-", "display",
        "list-style", "table-layout", "caption-side", "empty-cells", "box-sizing", "float", "clear",
    ];

    private static readonly string[] ForbiddenStyleText =
        ["url(", "expression", "@import", "javascript:", "vbscript:", "behavior", "-moz-binding", "\\", "/*", "<", "&#"];

    public static string Sanitize(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        if (Encoding.UTF8.GetByteCount(html) > MaxHtmlBytes)
        {
            var text = HtmlText.VisibleText(html);
            return HtmlText.PlainTextToHtml(Truncate(text, FallbackTextBytes));
        }

        var cleaner = new Cleaner();
        foreach (var token in HtmlText.Scan(html))
        {
            cleaner.Consume(token);
        }

        return cleaner.Finish();
    }

    /// <summary>Walks the tokens once, keeping the open allowed tags on a stack so the output is balanced.</summary>
    private sealed class Cleaner
    {
        private readonly StringBuilder _out = new();
        private readonly List<string> _stack = [];
        private string? _skipName;
        private int _skipDepth;

        public void Consume(HtmlText.Token token)
        {
            if (_skipName is not null)
            {
                Skip(token);
                return;
            }

            switch (token.Kind)
            {
                case HtmlText.TokenKind.Text:
                    _out.Append(HtmlText.EscapeText(HtmlText.DecodeEntities(token.Text)));
                    break;
                case HtmlText.TokenKind.Open:
                    // A tag the input never closed (cut at the end) is dropped, as browsers do.
                    if (token.Closed)
                    {
                        Open(token.Name, token.Attributes, token.SelfClosing);
                    }

                    break;
                case HtmlText.TokenKind.Close:
                    Close(token.Name);
                    break;
                case HtmlText.TokenKind.Ignored:
                    break;
            }
        }

        private void Skip(HtmlText.Token token)
        {
            if (token.Kind == HtmlText.TokenKind.Open && token.Name == _skipName && !token.SelfClosing)
            {
                _skipDepth++;
            }
            else if (token.Kind == HtmlText.TokenKind.Close && token.Name == _skipName)
            {
                _skipDepth--;
            }
            else
            {
                return;
            }

            if (_skipDepth == 0)
            {
                _skipName = null;
            }
        }

        private void Open(string name, string attributes, bool selfClosing)
        {
            if (DroppedWithContent.Contains(name))
            {
                if (!selfClosing && name != "embed")
                {
                    _skipName = name;
                    _skipDepth = 1;
                }
            }
            else if (AllowedTags.Contains(name))
            {
                _out.Append('<').Append(name).Append(CleanAttributes(name, attributes)).Append('>');
                if (!VoidTags.Contains(name))
                {
                    _stack.Add(name);
                }
            }
        }

        private void Close(string name)
        {
            if (!AllowedTags.Contains(name) || VoidTags.Contains(name))
            {
                return;
            }

            var index = _stack.LastIndexOf(name);
            if (index < 0)
            {
                return;
            }

            while (_stack.Count > index)
            {
                _out.Append("</").Append(_stack[^1]).Append('>');
                _stack.RemoveAt(_stack.Count - 1);
            }
        }

        public string Finish()
        {
            while (_stack.Count > 0)
            {
                _out.Append("</").Append(_stack[^1]).Append('>');
                _stack.RemoveAt(_stack.Count - 1);
            }

            return _out.ToString().Trim();
        }
    }

    private static string Truncate(string text, int bytes)
    {
        var total = 0;
        var output = new StringBuilder();
        foreach (var rune in text.EnumerateRunes())
        {
            total += rune.Utf8SequenceLength;
            if (total > bytes)
            {
                break;
            }

            output.Append(rune.ToString());
        }

        return output.ToString();
    }

    // MARK: - Attributes

    private static string CleanAttributes(string tag, string text)
    {
        var output = new StringBuilder();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (name, value) in HtmlText.ParseAttributes(text))
        {
            if (seen.Contains(name))
            {
                continue;
            }

            string? kept;
            if (name == "href" && tag == "a")
            {
                kept = AllowedUrl(value, allowData: false);
            }
            else if (name == "src" && tag == "img")
            {
                kept = AllowedUrl(value, allowData: true);
            }
            else if (name == "alt" && tag == "img")
            {
                kept = value;
            }
            else if (name == "style")
            {
                kept = CleanStyle(value);
            }
            else if (name.StartsWith("data-", StringComparison.Ordinal) && name.Length > 5)
            {
                kept = value;
            }
            else if (AllowedAttributes.Contains(name))
            {
                kept = value;
            }
            else
            {
                kept = null;
            }

            if (kept is null)
            {
                continue;
            }

            seen.Add(name);
            output.Append(' ').Append(name).Append("=\"").Append(HtmlText.EscapeAttribute(kept)).Append('"');
        }

        return output.ToString();
    }

    private static string? AllowedUrl(string value, bool allowData)
    {
        var trimmed = value.Trim();
        // Browsers ignore tabs and line breaks inside a scheme ("java\tscript:").
        var compact = new StringBuilder();
        foreach (var rune in trimmed.EnumerateRunes())
        {
            if (rune.Value > 0x20 && rune.Value != 0x7F)
            {
                compact.Append(rune.ToString());
            }
        }

        var text = compact.ToString();
        var colon = text.IndexOf(':', StringComparison.Ordinal);
        if (colon < 0)
        {
            return null;
        }

        var scheme = text[..colon].ToLowerInvariant();
        if (text.AsSpan(0, colon).IndexOfAny("/?#") >= 0)
        {
            return null;
        }

        if (scheme == "data")
        {
            if (!allowData)
            {
                return null;
            }

            var rest = text[(colon + 1)..].ToLowerInvariant();
            if (!rest.StartsWith("image/", StringComparison.Ordinal))
            {
                return null;
            }

            var tail = rest[6..];
            var end = tail.AsSpan().IndexOfAny(';', ',');
            var kind = end < 0 ? tail : tail[..end];
            return RasterTypes.Contains(kind) ? trimmed : null;
        }

        return AllowedSchemes.Contains(scheme) ? trimmed : null;
    }

    private static string? CleanStyle(string value)
    {
        var kept = new List<string>();
        foreach (var declaration in value.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var colon = declaration.IndexOf(':', StringComparison.Ordinal);
            if (colon < 0)
            {
                continue;
            }

            var property = TextUtil.TrimHorizontal(declaration[..colon]).ToLowerInvariant();
            var setting = TextUtil.TrimHorizontal(declaration[(colon + 1)..]);
            var lower = (property + ":" + setting).ToLowerInvariant();
            if (property.Length == 0 || setting.Length == 0 || !IsAllowedProperty(property)
                || ForbiddenStyleText.Any(f => lower.Contains(f, StringComparison.Ordinal)))
            {
                continue;
            }

            kept.Add($"{property}:{setting}");
        }

        return kept.Count == 0 ? null : string.Join(';', kept);
    }

    private static bool IsAllowedProperty(string property) =>
        AllowedStyleProperties.Any(allowed => allowed.EndsWith('-')
            ? property.StartsWith(allowed, StringComparison.Ordinal)
            : property == allowed || property.StartsWith(allowed + "-", StringComparison.Ordinal));
}
