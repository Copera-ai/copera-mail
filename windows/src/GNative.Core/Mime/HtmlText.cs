using System.Globalization;
using System.Text;

namespace GNative.Core.Mime;

/// <summary>
/// HTML and text utilities: escaping, HTML to plain text, <c>cid:</c> references and a tolerant tag scanner.
/// E-mail HTML is hostile and rarely well formed, so nothing here builds a tree: a scanner feeds functions that only
/// need to know "text or tag". Sanitizing for display belongs to another layer.
/// </summary>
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

    /// <summary>Escapes element content (<c>&amp;</c>, <c>&lt;</c>, <c>&gt;</c>).</summary>
    public static string EscapeText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var output = new StringBuilder(text.Length + 8);
        foreach (var c in text)
        {
            switch (c)
            {
                case '&': output.Append("&amp;"); break;
                case '<': output.Append("&lt;"); break;
                case '>': output.Append("&gt;"); break;
                default: output.Append(c); break;
            }
        }

        return output.ToString();
    }

    /// <summary>Escapes a double-quoted attribute value.</summary>
    public static string EscapeAttribute(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var output = new StringBuilder(text.Length + 8);
        foreach (var c in text)
        {
            switch (c)
            {
                case '&': output.Append("&amp;"); break;
                case '<': output.Append("&lt;"); break;
                case '>': output.Append("&gt;"); break;
                case '"': output.Append("&quot;"); break;
                case '\'': output.Append("&#39;"); break;
                default: output.Append(c); break;
            }
        }

        return output.ToString();
    }

    /// <summary>Plain text as HTML: escaped, each line break as <c>&lt;br&gt;</c> (Gmail's format).</summary>
    public static string PlainTextToHtml(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        return string.Join("<br>", normalized.Split('\n').Select(EscapeText));
    }

    // MARK: - Scanner

    internal enum TokenKind
    {
        Text,
        Open,
        Close,
        Ignored,
    }

    /// <summary>One piece of tolerant HTML: text, an opening or closing tag, or something ignored (comment, doctype).</summary>
    internal readonly record struct Token(TokenKind Kind, string Text, string Name, string Attributes, bool SelfClosing, bool Closed)
    {
        public static Token OfText(string text) => new(TokenKind.Text, text, string.Empty, string.Empty, false, false);

        public static Token Ignored => new(TokenKind.Ignored, string.Empty, string.Empty, string.Empty, false, false);

        public static Token OfClose(string name) => new(TokenKind.Close, string.Empty, name, string.Empty, false, false);

        public static Token OfOpen(string name, string attributes, bool selfClosing, bool closed) =>
            new(TokenKind.Open, string.Empty, name, attributes, selfClosing, closed);
    }

    /// <summary>Tokenizes tolerantly; never fails and never reads out of bounds, whatever the input.</summary>
    internal static List<Token> Scan(string html) => ScanWithOffsets(Encoding.UTF8.GetBytes(html)).Select(t => t.Token).ToList();

    /// <summary>Like <see cref="Scan"/>, with the UTF-8 offset where each token starts.</summary>
    internal static List<(Token Token, int Start)> ScanWithOffsets(byte[] bytes)
    {
        var scanner = new TagScanner(bytes);
        while (scanner.Position < bytes.Length)
        {
            scanner.Step();
        }

        var result = new List<(Token, int)>(scanner.Tokens.Count);
        for (var i = 0; i < scanner.Tokens.Count; i++)
        {
            result.Add((scanner.Tokens[i], scanner.Starts[i]));
        }

        return result;
    }

    private sealed class TagScanner(byte[] bytes)
    {
        private string? _rawUntil;

        public int Position { get; private set; }

        public List<Token> Tokens { get; } = [];

        public List<int> Starts { get; } = [];

        public void Step()
        {
            var before = Position;
            Advance();
            // Every step emits exactly one token.
            while (Starts.Count < Tokens.Count)
            {
                Starts.Add(before);
            }
        }

        private static bool IsNameByte(byte b) =>
            b is (>= 0x30 and <= 0x39) or (>= 0x41 and <= 0x5A) or (>= 0x61 and <= 0x7A) or 0x2D or 0x3A or 0x5F;

        private static bool IsAlpha(byte b) => b is (>= 0x41 and <= 0x5A) or (>= 0x61 and <= 0x7A);

        private Token Text(int from, int to) => Token.OfText(TextUtil.LossyUtf8(bytes.AsSpan(from, to - from)));

        private int? IndexOf(byte b, int from)
        {
            for (var cursor = from; cursor < bytes.Length; cursor++)
            {
                if (bytes[cursor] == b)
                {
                    return cursor;
                }
            }

            return null;
        }

        private bool HasPrefix(string prefix, int index)
        {
            var pattern = Encoding.UTF8.GetBytes(prefix);
            return index + pattern.Length <= bytes.Length && bytes.AsSpan(index, pattern.Length).SequenceEqual(pattern);
        }

        private int NameEnd(int start)
        {
            var end = start;
            while (end < bytes.Length && IsNameByte(bytes[end]))
            {
                end++;
            }

            return end;
        }

        private void Advance()
        {
            if (_rawUntil is { } name)
            {
                _rawUntil = null;
                if (ScanRawText(name))
                {
                    return;
                }
            }

            if (bytes[Position] != 0x3C)
            {
                var end = IndexOf(0x3C, Position) ?? bytes.Length;
                Tokens.Add(Text(Position, end));
                Position = end;
                return;
            }

            if (HasPrefix("<!--", Position))
            {
                ScanComment();
            }
            else if (HasPrefix("<!", Position) || HasPrefix("<?", Position))
            {
                Position = IndexOf(0x3E, Position) is { } close ? close + 1 : bytes.Length;
                Tokens.Add(Token.Ignored);
            }
            else if (Position + 2 < bytes.Length && bytes[Position + 1] == 0x2F && IsAlpha(bytes[Position + 2]))
            {
                ScanClosingTag();
            }
            else if (Position + 1 < bytes.Length && IsAlpha(bytes[Position + 1]))
            {
                ScanOpeningTag();
            }
            else
            {
                // A "<" that does not open a tag is text.
                Tokens.Add(Token.OfText("<"));
                Position++;
            }
        }

        /// <summary>Text of <c>script</c>/<c>style</c> up to the closing tag; false when there is none to emit.</summary>
        private bool ScanRawText(string name)
        {
            var needle = Encoding.UTF8.GetBytes("</" + name);
            var end = bytes.Length;
            var cursor = Position;
            while (cursor + needle.Length <= bytes.Length)
            {
                var match = true;
                for (var i = 0; i < needle.Length; i++)
                {
                    if (Lowercase(bytes[cursor + i]) != needle[i])
                    {
                        match = false;
                        break;
                    }
                }

                if (match)
                {
                    end = cursor;
                    break;
                }

                cursor++;
            }

            if (end <= Position)
            {
                return false;
            }

            Tokens.Add(Text(Position, end));
            Position = end;
            return true;
        }

        private void ScanComment()
        {
            var cursor = Position + 4;
            var end = bytes.Length;
            while (cursor + 2 < bytes.Length)
            {
                if (bytes[cursor] == 0x2D && bytes[cursor + 1] == 0x2D && bytes[cursor + 2] == 0x3E)
                {
                    end = cursor + 3;
                    break;
                }

                cursor++;
            }

            Tokens.Add(Token.Ignored);
            Position = end;
        }

        private void ScanClosingTag()
        {
            var end = NameEnd(Position + 2);
            var name = TextUtil.LossyUtf8(bytes.AsSpan(Position + 2, end - (Position + 2))).ToLowerInvariant();
            Position = IndexOf(0x3E, end) is { } close ? close + 1 : bytes.Length;
            Tokens.Add(Token.OfClose(name));
        }

        private void ScanOpeningTag()
        {
            var end = NameEnd(Position + 1);
            var name = TextUtil.LossyUtf8(bytes.AsSpan(Position + 1, end - (Position + 1))).ToLowerInvariant();
            byte? quote = null;
            var cursor = end;
            int? closedAt = null;
            while (cursor < bytes.Length)
            {
                var b = bytes[cursor];
                if (quote is { } open)
                {
                    if (b == open)
                    {
                        quote = null;
                    }
                }
                else if (b is 0x22 or 0x27)
                {
                    quote = b;
                }
                else if (b == 0x3E)
                {
                    closedAt = cursor;
                    break;
                }

                cursor++;
            }

            var attributeEnd = closedAt ?? bytes.Length;
            var attributes = TextUtil.LossyUtf8(bytes.AsSpan(end, attributeEnd - end)).TrimEnd();
            var selfClosing = attributes.EndsWith('/');
            attributes = attributes.TrimEnd('/');
            Position = closedAt is { } closed ? closed + 1 : bytes.Length;
            if (name is "script" or "style" && !selfClosing)
            {
                _rawUntil = name;
            }

            Tokens.Add(Token.OfOpen(name, attributes, selfClosing, closedAt is not null));
        }
    }

    internal static byte Lowercase(byte b) => b is >= 0x41 and <= 0x5A ? (byte)(b + 32) : b;

    // MARK: - Attributes and links

    /// <summary>Value of an attribute (name case-insensitive), entities decoded.</summary>
    internal static string? Attribute(string attributes, string wanted)
    {
        var lower = wanted.ToLowerInvariant();
        foreach (var (name, value) in ParseAttributes(attributes))
        {
            if (name == lower)
            {
                return value;
            }
        }

        return null;
    }

    /// <summary>All attributes as (name, value) in source order; a valueless attribute has an empty value.</summary>
    internal static List<(string Name, string Value)> ParseAttributes(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var result = new List<(string, string)>();
        var index = 0;
        static bool Space(byte b) => b is 0x20 or 0x09 or 0x0A or 0x0D or 0x0C;
        while (index < bytes.Length)
        {
            while (index < bytes.Length && (Space(bytes[index]) || bytes[index] == 0x2F))
            {
                index++;
            }

            var nameStart = index;
            while (index < bytes.Length && !Space(bytes[index]) && bytes[index] != 0x3D && bytes[index] != 0x2F)
            {
                index++;
            }

            var name = TextUtil.LossyUtf8(bytes.AsSpan(nameStart, index - nameStart)).ToLowerInvariant();
            while (index < bytes.Length && Space(bytes[index]))
            {
                index++;
            }

            var value = string.Empty;
            if (index < bytes.Length && bytes[index] == 0x3D)
            {
                index++;
                while (index < bytes.Length && Space(bytes[index]))
                {
                    index++;
                }

                if (index < bytes.Length && (bytes[index] == 0x22 || bytes[index] == 0x27))
                {
                    var quote = bytes[index];
                    var start = index + 1;
                    index = start;
                    while (index < bytes.Length && bytes[index] != quote)
                    {
                        index++;
                    }

                    value = TextUtil.LossyUtf8(bytes.AsSpan(start, index - start));
                    index = Math.Min(index + 1, bytes.Length);
                }
                else
                {
                    var start = index;
                    while (index < bytes.Length && !Space(bytes[index]))
                    {
                        index++;
                    }

                    value = TextUtil.LossyUtf8(bytes.AsSpan(start, index - start));
                }
            }

            if (name.Length > 0)
            {
                result.Add((name, DecodeEntities(value)));
            }
        }

        return result;
    }

    /// <summary>The http(s) <c>href</c> of the anchors, in document order, without repeats.</summary>
    public static IReadOnlyList<string> Links(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        var output = new List<string>();
        foreach (var token in Scan(html))
        {
            if (token.Kind != TokenKind.Open || token.Name != "a")
            {
                continue;
            }

            if (Attribute(token.Attributes, "href")?.Trim() is not { } href)
            {
                continue;
            }

            if ((href.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || href.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                && !output.Contains(href))
            {
                output.Add(href);
            }
        }

        return output;
    }

    // MARK: - Entities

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

    /// <summary>The <c>cid:</c> ids the HTML references (<c>src="cid:abc"</c>, <c>url(cid:abc)</c>), decoded, lower case, sorted, unique.</summary>
    internal static List<string> CidReferences(string html)
    {
        var found = new SortedSet<string>(StringComparer.Ordinal);
        var search = 0;
        while (search < html.Length)
        {
            var at = html.IndexOf("cid:", search, StringComparison.OrdinalIgnoreCase);
            if (at < 0)
            {
                break;
            }

            var start = at + 4;
            var end = start;
            while (end < html.Length && !(char.IsWhiteSpace(html[end]) || html[end] is '"' or '\'' or ')' or '<' or '>'))
            {
                end++;
            }

            var identifier = TextUtil.LossyUtf8(HeaderCodec.PercentDecode(DecodeEntities(html[start..end])));
            if (identifier.Length > 0)
            {
                found.Add(identifier.ToLowerInvariant());
            }

            search = start;
        }

        return [.. found];
    }
}
