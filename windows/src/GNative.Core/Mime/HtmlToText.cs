using System.Text;

namespace GNative.Core.Mime;

public static partial class HtmlText
{
    /// <summary>How many levels of <c>&gt; </c> the text writes: a hostile chain of nested blockquotes must not turn each line into megabytes.</summary>
    internal const int MaxQuoteMarkers = 16;

    private static readonly HashSet<string> BlockElements = new(StringComparer.Ordinal)
    {
        "div", "p", "h1", "h2", "h3", "h4", "h5", "h6", "ul", "ol", "li", "table", "tr", "blockquote", "pre", "section", "article",
        "header", "footer", "nav", "aside", "form", "fieldset", "address", "dl", "dt", "dd", "center", "hr", "figure", "figcaption", "main",
    };

    private static readonly HashSet<string> ParagraphElements = new(StringComparer.Ordinal)
    {
        "p", "h1", "h2", "h3", "h4", "h5", "h6", "blockquote", "pre", "ul", "ol", "table",
    };

    internal static readonly HashSet<string> HiddenElements = new(StringComparer.Ordinal)
    {
        "script", "style", "head", "title", "template",
    };

    /// <summary>
    /// Converts HTML to plain text in the style of Gmail's <c>text/plain</c> alternative: blocks and <c>&lt;br&gt;</c> become line breaks,
    /// list items <c>* item</c>, blockquotes lines with <c>&gt; </c>, links <c>text &lt;url&gt;</c>, images with alt <c>[image: alt]</c>.
    /// </summary>
    public static string ToText(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        var writer = new TextWriter();
        foreach (var token in Scan(html))
        {
            switch (token.Kind)
            {
                case TokenKind.Text:
                    writer.PushText(DecodeEntities(token.Text));
                    break;
                case TokenKind.Open:
                    writer.Open(token.Name, token.Attributes);
                    if (token.SelfClosing)
                    {
                        writer.Close(token.Name);
                    }

                    break;
                case TokenKind.Close:
                    writer.Close(token.Name);
                    break;
                case TokenKind.Ignored:
                    break;
            }
        }

        return writer.Finish();
    }

    /// <summary>The visible text of an HTML fragment (no tags, entities decoded, whitespace collapsed).</summary>
    internal static string VisibleText(string html)
    {
        var output = new StringBuilder();
        var hidden = 0;
        foreach (var token in Scan(html))
        {
            switch (token.Kind)
            {
                case TokenKind.Text when hidden == 0:
                    output.Append(DecodeEntities(token.Text));
                    break;
                case TokenKind.Open when HiddenElements.Contains(token.Name):
                    hidden++;
                    break;
                case TokenKind.Close when HiddenElements.Contains(token.Name):
                    hidden = Math.Max(0, hidden - 1);
                    break;
            }
        }

        return string.Join(' ', TextUtil.SplitWhere(output.ToString(), c => char.IsWhiteSpace(c) || c is '\u200B' or '\uFEFF'));
    }

    private sealed class TextWriter
    {
        private readonly List<byte> _out = [];
        private readonly List<(string? Href, int Start)> _links = [];
        private bool _atLineStart = true;
        private bool _pendingSpace;
        private int? _pendingBlank;
        private int _quoteDepth;
        private int _preDepth;
        private int _hiddenDepth;

        private static byte[] Marker(int depth) => Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("> ", Math.Min(depth, MaxQuoteMarkers))));

        private byte[] Prefix => Marker(_quoteDepth);

        /// <summary>The line being written is only <c>--</c> (without the quote markers).</summary>
        private bool CurrentLineIsSignatureDelimiter()
        {
            var start = _out.LastIndexOf(0x0A) + 1;
            while (start < _out.Count && (_out[start] == 0x3E || _out[start] == 0x20))
            {
                start++;
            }

            return _out.Count - start == 2 && _out[start] == 0x2D && _out[start + 1] == 0x2D;
        }

        private void EndLine()
        {
            // A line that is only "--" is the signature delimiter, which plain text writes as "-- ".
            if (CurrentLineIsSignatureDelimiter())
            {
                _out.Add(0x20);
            }

            _out.Add(0x0A);
            _atLineStart = true;
        }

        private void LineBreak()
        {
            _pendingSpace = false;
            if (!_atLineStart)
            {
                EndLine();
            }
        }

        private void BlankLine()
        {
            LineBreak();
            _pendingBlank = _quoteDepth;
        }

        private void BeginLineIfNeeded()
        {
            if (!_atLineStart)
            {
                return;
            }

            if (_pendingBlank is { } depth)
            {
                _pendingBlank = null;
                if (_out.Count > 0)
                {
                    var marker = Marker(depth).ToList();
                    while (marker.Count > 0 && marker[^1] == 0x20)
                    {
                        marker.RemoveAt(marker.Count - 1);
                    }

                    var tail = new List<byte> { 0x0A };
                    tail.AddRange(marker);
                    tail.Add(0x0A);
                    var endsWithTail = _out.Count >= tail.Count && _out.GetRange(_out.Count - tail.Count, tail.Count).SequenceEqual(tail);
                    if (!endsWithTail)
                    {
                        _out.AddRange(marker);
                        _out.Add(0x0A);
                    }
                }
            }

            _out.AddRange(Prefix);
            _atLineStart = false;
        }

        public void PushText(string text)
        {
            if (_hiddenDepth != 0 || text.Length == 0)
            {
                return;
            }

            if (_preDepth > 0)
            {
                var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
                for (var index = 0; index < lines.Length; index++)
                {
                    if (index > 0)
                    {
                        _pendingSpace = false;
                        _out.Add(0x0A);
                        _atLineStart = true;
                    }

                    if (lines[index].Length > 0)
                    {
                        BeginLineIfNeeded();
                        _out.AddRange(Encoding.UTF8.GetBytes(lines[index]));
                    }
                }

                return;
            }

            foreach (var rune in text.EnumerateRunes())
            {
                if (rune.Value == 0xA0)
                {
                    BeginLineIfNeeded();
                    _out.Add(0x20);
                }
                else if (Rune.IsWhiteSpace(rune))
                {
                    _pendingSpace = true;
                }
                else
                {
                    if (_pendingSpace && !_atLineStart)
                    {
                        _out.Add(0x20);
                    }

                    _pendingSpace = false;
                    BeginLineIfNeeded();
                    _out.AddRange(Encoding.UTF8.GetBytes(rune.ToString()));
                }
            }
        }

        private void HardBreak()
        {
            _pendingSpace = false;
            if (_atLineStart)
            {
                var marker = Prefix.ToList();
                while (marker.Count > 0 && marker[^1] == 0x20)
                {
                    marker.RemoveAt(marker.Count - 1);
                }

                _out.AddRange(marker);
            }

            EndLine();
        }

        private void Image(string attributes)
        {
            var alt = (Attribute(attributes, "alt") ?? string.Empty).Trim();
            if (alt.Length > 0)
            {
                PushText($"[image: {alt}]");
            }
        }

        private void OpenAnchor(string attributes)
        {
            string? href = null;
            if (Attribute(attributes, "href")?.Trim() is { } value
                && (value.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                    || value.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                    || value.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase)))
            {
                href = value;
            }

            _links.Add((href, _out.Count));
        }

        /// <summary>After the text of a link, appends its address unless the text already shows it.</summary>
        private void CloseAnchor()
        {
            if (_links.Count == 0)
            {
                return;
            }

            var link = _links[^1];
            _links.RemoveAt(_links.Count - 1);
            if (link.Href is not { } href)
            {
                return;
            }

            var from = Math.Min(link.Start, _out.Count);
            var shown = TextUtil.LossyUtf8(_out.GetRange(from, _out.Count - from).ToArray()).Trim();
            var bare = href.StartsWith("mailto:", StringComparison.Ordinal) ? href[7..] : href;
            var same = shown == href || shown == bare || shown.TrimEnd('/') == href.TrimEnd('/');
            if (!same && shown.Length > 0)
            {
                _out.AddRange(Encoding.UTF8.GetBytes($" <{href}>"));
            }
        }

        public void Open(string name, string attributes)
        {
            if (name == "body")
            {
                _hiddenDepth = 0;
            }

            if (HiddenElements.Contains(name))
            {
                _hiddenDepth++;
                return;
            }

            if (_hiddenDepth > 0)
            {
                return;
            }

            switch (name)
            {
                case "br":
                    HardBreak();
                    break;
                case "img":
                    Image(attributes);
                    break;
                case "a":
                    OpenAnchor(attributes);
                    break;
                case "li":
                    LineBreak();
                    BeginLineIfNeeded();
                    _out.AddRange("* "u8.ToArray());
                    break;
                case "td" or "th":
                    _pendingSpace = true;
                    break;
                case "blockquote":
                    BlankLine();
                    _quoteDepth++;
                    break;
                case "pre":
                    BlankLine();
                    _preDepth++;
                    break;
                default:
                    if (ParagraphElements.Contains(name))
                    {
                        BlankLine();
                    }
                    else if (BlockElements.Contains(name))
                    {
                        LineBreak();
                    }

                    break;
            }
        }

        public void Close(string name)
        {
            if (HiddenElements.Contains(name))
            {
                _hiddenDepth = Math.Max(0, _hiddenDepth - 1);
                return;
            }

            if (_hiddenDepth > 0)
            {
                return;
            }

            switch (name)
            {
                case "a":
                    CloseAnchor();
                    break;
                case "blockquote":
                    LineBreak();
                    _quoteDepth = Math.Max(0, _quoteDepth - 1);
                    BlankLine();
                    break;
                case "pre":
                    _preDepth = Math.Max(0, _preDepth - 1);
                    BlankLine();
                    break;
                default:
                    if (ParagraphElements.Contains(name))
                    {
                        BlankLine();
                    }
                    else if (BlockElements.Contains(name))
                    {
                        LineBreak();
                    }

                    break;
            }
        }

        public string Finish()
        {
            var length = _out.Count;
            while (length > 0 && (_out[length - 1] == 0x0A || _out[length - 1] == 0x20))
            {
                length--;
            }

            return TextUtil.LossyUtf8(_out.GetRange(0, length).ToArray());
        }
    }
}
