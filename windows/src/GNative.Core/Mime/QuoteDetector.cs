using System.Text;

namespace GNative.Core.Mime;

/// <summary>What kind of quote was recognized.</summary>
public enum QuoteKind
{
    /// <summary><c>div</c>/<c>blockquote</c> with the <c>gmail_quote</c> class.</summary>
    Gmail,

    /// <summary><c>&lt;blockquote type="cite"&gt;</c> (Apple Mail and others).</summary>
    Cite,

    /// <summary><c>&lt;div class="moz-cite-prefix"&gt;</c> (Thunderbird).</summary>
    Thunderbird,

    /// <summary>Outlook markers.</summary>
    Outlook,

    /// <summary><c>yahoo_quoted</c>.</summary>
    Yahoo,

    /// <summary>A plain <c>&lt;blockquote&gt;</c> right after an attribution line.</summary>
    Blockquote,

    /// <summary>Text lines starting with <c>&gt;</c>.</summary>
    TextPrefix,

    /// <summary>An attribution line ("On ... wrote:") followed by <c>&gt;</c> lines.</summary>
    TextAttribution,

    /// <summary><c>-----Original Message-----</c> or the Outlook header block.</summary>
    TextSeparator,
}

/// <summary>A message split into its new body and the quote.</summary>
/// <param name="Body">The new part (the whole message when there is no quote).</param>
/// <param name="Quoted">The quote, from the cut point on.</param>
/// <param name="Kind">What kind of quote it is.</param>
public sealed record QuoteSplit(string Body, string? Quoted, QuoteKind? Kind);

/// <summary>
/// Quoted-text detection for the "Show quoted text" fold of the conversation viewer. Heuristic: it returns one cut point, and
/// everything after it (the "On ... wrote:" line included) is the quote.
/// Not a quote: a forward (the forwarded content is the message), and a message that would be all quote (nothing visible before
/// the cut point), so the whole message is never hidden.
/// </summary>
public static class QuoteDetector
{
    private const int AttributionWindow = 4_096;
    private const int ForwardProbeBytes = 4_096;
    private const int ForwardProbeChars = 64;
    private const int TailChars = 512;

    private static readonly string[] WroteWords =
    [
        "wrote", "escreveu", "escribió", "escribio", "a écrit", "a ecrit", "schrieb", "ha scritto", "schreef", "написал", "napsal",
        "napisał", "napisala", "skrev", "kirjoitti", "写道", "寫道", "書きました", "작성", "yazdı",
    ];

    private static readonly string[] CjkWords = ["写道", "寫道", "書きました", "작성"];

    private static readonly string[] AttributionStarts =
        ["on ", "em ", "el ", "le ", "am ", "il ", "op ", "den ", "dne ", "w dniu ", "в ", "kl. ", "i går ", "on\u00a0"];

    private static readonly HashSet<string> HeaderFields = new(StringComparer.Ordinal)
    {
        "from", "sent", "date", "to", "cc", "subject", "de", "enviado", "enviada", "para", "assunto", "data", "von", "gesendet", "an",
        "betreff", "datum", "da", "inviato", "a", "oggetto", "objet", "envoyé", "à", "objeto", "enviado el",
    };

    private static readonly HashSet<string> OriginalMessageTitles = new(StringComparer.Ordinal)
    {
        "original message", "mensagem original", "mensaje original", "message d'origine", "ursprüngliche nachricht", "messaggio originale",
    };

    private static readonly string[] ForwardTitles = ["forwarded message", "mensagem encaminhada", "mensaje reenviado"];

    private static readonly HashSet<string> SenderNames = new(StringComparer.Ordinal) { "from", "de", "von", "da" };

    private static readonly HashSet<string> SubjectNames = new(StringComparer.Ordinal)
    {
        "subject", "assunto", "betreff", "oggetto", "objet", "objeto",
    };

    public static QuoteSplit SplitHtml(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        var bytes = Encoding.UTF8.GetBytes(html);
        if (FindQuoteHtml(bytes) is not var (start, kind) || HtmlText.VisibleText(TextUtil.LossyUtf8(bytes.AsSpan(0, start))).Length == 0)
        {
            return new QuoteSplit(html, null, null);
        }

        return new QuoteSplit(TextUtil.LossyUtf8(bytes.AsSpan(0, start)), TextUtil.LossyUtf8(bytes.AsSpan(start)), kind);
    }

    /// <summary>
    /// What the user wrote in a reply or forward draft: the visible text before the quote (all of it when there is no quote), and whether
    /// a quote is there. A draft that holds only the quoted original has no text ("empty draft").
    /// </summary>
    public static (string Text, bool HasQuote) DraftText(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        var bytes = Encoding.UTF8.GetBytes(html);
        if (FindQuoteHtml(bytes) is not var (start, _))
        {
            return (HtmlText.VisibleText(html), false);
        }

        return (HtmlText.VisibleText(TextUtil.LossyUtf8(bytes.AsSpan(0, start))), true);
    }

    public static QuoteSplit SplitText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var bytes = Encoding.UTF8.GetBytes(text);
        if (FindQuoteText(text) is not var (start, kind) || TextUtil.LossyUtf8(bytes.AsSpan(0, start)).Trim().Length == 0)
        {
            return new QuoteSplit(text, null, null);
        }

        return new QuoteSplit(TextUtil.LossyUtf8(bytes.AsSpan(0, start)), TextUtil.LossyUtf8(bytes.AsSpan(start)), kind);
    }

    public static bool HasQuotedHtml(string html) => SplitHtml(html).Quoted is not null;

    public static bool HasQuotedText(string text) => SplitText(text).Quoted is not null;

    // MARK: - Attribution ("On ... wrote:")

    private static bool EndsWithColon(string lower) => lower.EndsWith(':') || lower.EndsWith('：');

    /// <summary>True when the text (one or more lines already joined) is an attribution line.</summary>
    private static bool IsAttribution(string joined)
    {
        var line = joined.Trim();
        var lower = line.ToLowerInvariant();
        if (!EndsWithColon(lower) || line.Length > 400 || !WroteWords.Any(w => lower.Contains(w, StringComparison.Ordinal)))
        {
            return false;
        }

        // CJK usually starts with the date, without the "On ".
        var cjk = CjkWords.Any(w => lower.Contains(w, StringComparison.Ordinal));
        return cjk || AttributionStarts.Any(s => lower.StartsWith(s, StringComparison.Ordinal));
    }

    /// <summary>True when the text ends with an attribution phrase ("... wrote:"): decides whether a bare blockquote is a quote.</summary>
    private static bool TextEndsWithAttribution(string text)
    {
        var tail = text.Length > 300 ? text[^300..] : text;
        var lower = tail.Trim().ToLowerInvariant();
        if (!EndsWithColon(lower))
        {
            return false;
        }

        if (WroteWords.Any(w => lower.EndsWith(w + ":", StringComparison.Ordinal)
            || lower.EndsWith(w + " :", StringComparison.Ordinal)
            || lower.EndsWith(w + "：", StringComparison.Ordinal)))
        {
            return true;
        }

        return lower.Contains("schrieb", StringComparison.Ordinal) || lower.Contains("schreef", StringComparison.Ordinal);
    }

    // MARK: - HTML

    private static bool HasClass(string attributes, string wanted)
    {
        if (HtmlText.Attribute(attributes, "class") is not { } classes)
        {
            return false;
        }

        return TextUtil.SplitWhitespace(classes).Any(c => string.Equals(c, wanted, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The strip Outlook puts before the "From:/Sent:/To:/Subject:" block.</summary>
    private static bool IsOutlookHeaderBorder(string attributes)
    {
        if (HtmlText.Attribute(attributes, "style") is not { } style)
        {
            return false;
        }

        var compact = new string(style.Where(c => !char.IsWhiteSpace(c)).ToArray()).ToLowerInvariant();
        return compact.Contains("border-top:solid#e1e1e1", StringComparison.Ordinal)
            || compact.Contains("border-top:solid#b5c4df", StringComparison.Ordinal);
    }

    private static QuoteKind? QuoteKindOf(string name, string attributes)
    {
        if (HasClass(attributes, "gmail_quote") || HasClass(attributes, "gmail_quote_container"))
        {
            return QuoteKind.Gmail;
        }

        if (HasClass(attributes, "yahoo_quoted"))
        {
            return QuoteKind.Yahoo;
        }

        if (HasClass(attributes, "moz-cite-prefix"))
        {
            return QuoteKind.Thunderbird;
        }

        if (name == "blockquote" && string.Equals(HtmlText.Attribute(attributes, "type"), "cite", StringComparison.OrdinalIgnoreCase))
        {
            return QuoteKind.Cite;
        }

        if (HtmlText.Attribute(attributes, "id")?.ToLowerInvariant() is { } id && (id.Contains("divrplyfwdmsg", StringComparison.Ordinal) || id == "appendonsend"))
        {
            return QuoteKind.Outlook;
        }

        if (HasClass(attributes, "OutlookMessageHeader"))
        {
            return QuoteKind.Outlook;
        }

        if (name == "div" && IsOutlookHeaderBorder(attributes))
        {
            return QuoteKind.Outlook;
        }

        return null;
    }

    private static bool IsSpace(byte b) => b is 0x20 or 0x09 or 0x0A or 0x0D or 0x0C;

    private static byte[] AsciiLower(ReadOnlySpan<byte> bytes)
    {
        var result = new byte[bytes.Length];
        for (var i = 0; i < bytes.Length; i++)
        {
            result[i] = HtmlText.Lowercase(bytes[i]);
        }

        return result;
    }

    /// <summary>If the previous element (ignoring spaces) is the <c>&lt;hr&gt;</c> Outlook puts before the quoted header, its position.</summary>
    private static int? OutlookHrBefore(byte[] bytes, int start)
    {
        var end = start;
        while (end > 0 && IsSpace(bytes[end - 1]))
        {
            end--;
        }

        var open = end == 0 ? -1 : Array.LastIndexOf(bytes, (byte)0x3C, end - 1);
        if (open < 0 || end - open <= 3 || bytes[end - 1] != 0x3E)
        {
            return null;
        }

        var tag = AsciiLower(bytes.AsSpan(open + 1, end - (open + 1)));
        return tag.Length >= 2 && tag[0] == 0x68 && tag[1] == 0x72 ? open : null;
    }

    /// <summary>Extends the cut point backwards to the element that holds only the attribution line right before it.</summary>
    private static int ExtendToAttribution(byte[] bytes, int start)
    {
        var windowStart = Math.Max(0, start - AttributionWindow);
        while (windowStart < start && (bytes[windowStart] & 0xC0) == 0x80)
        {
            windowStart++;
        }

        var lower = AsciiLower(bytes.AsSpan(windowStart, start - windowStart));
        var best = -1;
        foreach (var candidate in new[] { "<div", "<p ", "<p>" })
        {
            var at = LastIndexOf(Encoding.UTF8.GetBytes(candidate), lower);
            if (at > best)
            {
                best = at;
            }
        }

        if (best < 0)
        {
            return start;
        }

        var between = HtmlText.VisibleText(TextUtil.LossyUtf8(bytes.AsSpan(windowStart + best, start - (windowStart + best))));
        return between.Length <= 400 && TextEndsWithAttribution(between) ? windowStart + best : start;
    }

    private static int LastIndexOf(byte[] pattern, byte[] haystack)
    {
        if (haystack.Length < pattern.Length)
        {
            return -1;
        }

        for (var index = haystack.Length - pattern.Length; index >= 0; index--)
        {
            if (haystack.AsSpan(index, pattern.Length).SequenceEqual(pattern))
            {
                return index;
            }
        }

        return -1;
    }

    /// <summary>The first visible characters from <paramref name="from"/> on (a bounded window), whitespace collapsed.</summary>
    private static string VisiblePrefix(byte[] bytes, int from)
    {
        var end = Math.Min(bytes.Length, from + ForwardProbeBytes);
        while (end < bytes.Length && (bytes[end] & 0xC0) == 0x80)
        {
            end++;
        }

        return TextUtil.Prefix(HtmlText.VisibleText(TextUtil.LossyUtf8(bytes.AsSpan(from, end - from))), ForwardProbeChars);
    }

    private static (int Start, QuoteKind Kind)? FindQuoteHtml(byte[] bytes)
    {
        var tail = string.Empty;
        var hidden = 0;
        foreach (var (token, start) in HtmlText.ScanWithOffsets(bytes))
        {
            if (token.Kind == HtmlText.TokenKind.Text && hidden == 0)
            {
                tail += HtmlText.DecodeEntities(token.Text);
                if (Encoding.UTF8.GetByteCount(tail) > TailChars * 8)
                {
                    tail = TextUtil.Suffix(tail, TailChars);
                }

                continue;
            }

            if (token.Kind == HtmlText.TokenKind.Close && HtmlText.HiddenElements.Contains(token.Name))
            {
                hidden = Math.Max(0, hidden - 1);
                continue;
            }

            if (token.Kind != HtmlText.TokenKind.Open)
            {
                continue;
            }

            if (HtmlText.HiddenElements.Contains(token.Name))
            {
                if (!token.SelfClosing)
                {
                    hidden++;
                }

                continue;
            }

            if (hidden != 0)
            {
                continue;
            }

            var kind = QuoteKindOf(token.Name, token.Attributes);
            // Without its own markup: only a quote if the attribution line comes right before.
            if (kind is null && token.Name == "blockquote" && TextEndsWithAttribution(tail))
            {
                kind = QuoteKind.Blockquote;
            }

            if (kind is not { } found)
            {
                continue;
            }

            var at = start;
            switch (found)
            {
                case QuoteKind.Outlook:
                    at = OutlookHrBefore(bytes, at) ?? at;
                    break;
                case QuoteKind.Cite or QuoteKind.Blockquote:
                    at = ExtendToAttribution(bytes, at);
                    break;
            }

            // A forward is not a quote.
            if (VisiblePrefix(bytes, at).ToLowerInvariant().StartsWith("---------- forwarded message", StringComparison.Ordinal))
            {
                continue;
            }

            return (at, found);
        }

        return null;
    }

    // MARK: - Text

    private readonly record struct Line(int Start, string Text);

    private static List<Line> LinesOf(string text)
    {
        var result = new List<Line>();
        var bytes = Encoding.UTF8.GetBytes(text);
        var start = 0;
        while (start < bytes.Length)
        {
            var end = start;
            while (end < bytes.Length && bytes[end] != 0x0A)
            {
                end++;
            }

            var content = end;
            while (content > start && (bytes[content - 1] == 0x0D || bytes[content - 1] == 0x0A))
            {
                content--;
            }

            result.Add(new Line(start, TextUtil.LossyUtf8(bytes.AsSpan(start, content - start))));
            start = Math.Min(end + 1, bytes.Length);
            if (end >= bytes.Length)
            {
                break;
            }
        }

        return result;
    }

    private static bool IsBlank(string text) => TextUtil.TrimHorizontal(text).Length == 0;

    private static bool IsQuotedLine(string line)
    {
        var index = 0;
        while (index < line.Length && (line[index] == ' ' || line[index] == '\t'))
        {
            index++;
        }

        return index < line.Length && line[index] == '>';
    }

    private static string HeaderName(string line)
    {
        var index = 0;
        while (index < line.Length && (line[index] == '*' || line[index] == ' '))
        {
            index++;
        }

        var trimmed = line[index..];
        var colon = trimmed.IndexOf(':', StringComparison.Ordinal);
        return colon < 0 ? string.Empty : trimmed[..colon].Trim('*').Trim().ToLowerInvariant();
    }

    private static bool IsHeaderLine(string line)
    {
        var name = HeaderName(line);
        return name.Length > 0 && HeaderFields.Contains(name);
    }

    private static bool IsOriginalMessageSeparator(string line)
    {
        var trimmed = line.Trim();
        var dashes = TextUtil.TrimHorizontal(trimmed.ToLowerInvariant().Trim('-'));
        if (trimmed.StartsWith("--", StringComparison.Ordinal) && OriginalMessageTitles.Contains(dashes))
        {
            return true;
        }

        return Encoding.UTF8.GetByteCount(trimmed) >= 20 && trimmed.All(c => c == '_');
    }

    private static bool IsForwardSeparator(string line)
    {
        var core = TextUtil.TrimHorizontal(line.Trim().ToLowerInvariant().Trim('-'));
        return ForwardTitles.Any(p => core.StartsWith(p, StringComparison.Ordinal));
    }

    private static (int Start, QuoteKind Kind)? FindQuoteText(string text)
    {
        var all = LinesOf(text);
        var index = 0;
        while (index < all.Count)
        {
            var line = all[index].Text;
            if (AttributionQuote(all, index) is { } found)
            {
                return found;
            }

            if (IsQuotedLine(line))
            {
                var end = index;
                while (end < all.Count && IsQuotedLine(all[end].Text))
                {
                    end++;
                }

                var reachesEnd = all.Skip(end).All(l => IsBlank(l.Text));
                if (end - index >= 2 || reachesEnd)
                {
                    return (all[index].Start, QuoteKind.TextPrefix);
                }

                index = end;
                continue;
            }

            if (IsOriginalMessageSeparator(line))
            {
                var headersFollow = all.Skip(index + 1).Where(l => !IsBlank(l.Text)).Take(3).Count(l => IsHeaderLine(l.Text)) >= 2;
                if (headersFollow || TextUtil.TrimHorizontal(line).StartsWith("--", StringComparison.Ordinal))
                {
                    return (all[index].Start, QuoteKind.TextSeparator);
                }
            }

            // Outlook header block without separator: From/Sent/To/Subject in sequence (the header of a forward does not count).
            var afterForward = index > 0 && IsForwardSeparator(all[index - 1].Text);
            if (IsHeaderLine(line) && !afterForward)
            {
                var block = 0;
                while (index + block < all.Count && IsHeaderLine(all[index + block].Text))
                {
                    block++;
                }

                var names = all.Skip(index).Take(block).Select(l => HeaderName(l.Text)).ToList();
                if (SenderNames.Contains(names[0]) && block >= 3 && names.Any(SubjectNames.Contains))
                {
                    var startsAtSeparator = index > 0 && IsOriginalMessageSeparator(all[index - 1].Text);
                    return (startsAtSeparator ? all[index - 1].Start : all[index].Start, QuoteKind.TextSeparator);
                }

                // Not Outlook's block: skip it whole (thousands of "Field: value" lines must not be revisited one by one).
                index += Math.Max(block, 1);
                continue;
            }

            index++;
        }

        return null;
    }

    /// <summary>An attribution (up to three lines) followed by quoted lines.</summary>
    private static (int Start, QuoteKind Kind)? AttributionQuote(List<Line> all, int index)
    {
        if (IsQuotedLine(all[index].Text))
        {
            return null;
        }

        for (var span = 1; span <= 3; span++)
        {
            if (index + span > all.Count)
            {
                continue;
            }

            var parts = all.Skip(index).Take(span).Select(l => TextUtil.TrimHorizontal(l.Text)).ToList();
            // A wrapped attribution has no blank lines in the middle (nor starts with one).
            if (parts.Any(p => p.Length == 0))
            {
                break;
            }

            if (IsAttribution(string.Join(' ', parts)))
            {
                var next = all.Skip(index + span).Cast<Line?>().FirstOrDefault(l => !IsBlank(l!.Value.Text));
                if (next is { } n && IsQuotedLine(n.Text))
                {
                    return (all[index].Start, QuoteKind.TextAttribution);
                }
            }
        }

        return null;
    }
}
