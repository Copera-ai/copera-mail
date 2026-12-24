namespace GNative.Core.Mime;

/// <summary>What the starting points need to know about the user.</summary>
public sealed record ComposeContext(Mailbox From, IReadOnlyList<string> MyAddresses)
{
    /// <summary>The user's zone (seconds east of UTC), for the attribution date.</summary>
    public int UtcOffsetSeconds { get; init; }

    public Signature? Signature { get; init; }

    /// <summary>HTML fragment to quote instead of the whole message ("Selection Quoting: Selected").</summary>
    public string? Selection { get; init; }

    internal bool IsMine(Mailbox mailbox) =>
        MyAddresses.Any(mailbox.SameAddress) || mailbox.SameAddress(From.Address);
}

/// <summary>Starting points of the composer: new message, reply, reply all, forward, forward as attachment.</summary>
public static class Compose
{
    private const int MaxReferences = 25;
    private const string EmptyLine = "<div dir=\"ltr\"><br></div>";

    internal static string EditorHtml(string? quote, Signature? signature)
    {
        var sig = signature is null ? string.Empty : GmailHtml.SignatureBlock(signature);
        if (quote is null)
        {
            return EmptyLine + sig;
        }

        if (signature?.Placement == SignaturePlacement.BeforeQuote)
        {
            return $"{EmptyLine}{sig}<br>{quote}";
        }

        return $"{EmptyLine}<br>{quote}{sig}";
    }

    public static OutgoingMessage NewMessage(ComposeContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new OutgoingMessage(context.From) { Html = EditorHtml(null, context.Signature) };
    }

    // MARK: - Subject and thread

    public static string ReplySubject(string subject)
    {
        ArgumentNullException.ThrowIfNull(subject);
        var trimmed = subject.Trim();
        return trimmed.ToLowerInvariant().StartsWith("re:", StringComparison.Ordinal) ? trimmed : $"Re: {trimmed}";
    }

    public static string ForwardSubject(string subject)
    {
        ArgumentNullException.ThrowIfNull(subject);
        var trimmed = subject.Trim();
        var lower = trimmed.ToLowerInvariant();
        return lower.StartsWith("fwd:", StringComparison.Ordinal) || lower.StartsWith("fw:", StringComparison.Ordinal) ? trimmed : $"Fwd: {trimmed}";
    }

    /// <summary>
    /// <c>In-Reply-To</c> and <c>References</c> of a reply: the original's references (else its In-Reply-To) plus its own id; no repeats;
    /// 25 at most (the first and the last 24).
    /// </summary>
    public static (string? InReplyTo, IReadOnlyList<string> References) ThreadHeaders(MessageHeaders original)
    {
        ArgumentNullException.ThrowIfNull(original);
        var parent = string.IsNullOrEmpty(original.MessageId) ? null : original.MessageId;
        var references = (original.References.Count == 0 ? original.InReplyTo : original.References).ToList();
        if (parent is not null && (references.Count == 0 || references[^1] != parent))
        {
            references.Add(parent);
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        references = references.Where(seen.Add).ToList();
        if (references.Count > MaxReferences)
        {
            references = [references[0], .. references.Skip(references.Count - (MaxReferences - 1))];
        }

        return (parent, references);
    }

    // MARK: - Recipients

    private static void AppendUnique(List<Mailbox> list, Mailbox mailbox)
    {
        if (!list.Exists(m => m.SameAddress(mailbox.Address)))
        {
            list.Add(mailbox);
        }
    }

    /// <summary>(To, Cc) of a reply (<paramref name="replyAll"/>: to everyone).</summary>
    public static (IReadOnlyList<Mailbox> To, IReadOnlyList<Mailbox> Cc) ReplyRecipients(
        MessageHeaders original, ComposeContext context, bool replyAll)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(context);
        var fromMe = original.From.Any(context.IsMine);
        IReadOnlyList<Mailbox> primary;
        if (fromMe && original.To.Count > 0)
        {
            primary = original.To;
        }
        else if (original.ReplyTo.Count > 0)
        {
            primary = original.ReplyTo;
        }
        else
        {
            primary = original.From;
        }

        var to = new List<Mailbox>();
        foreach (var mailbox in primary)
        {
            AppendUnique(to, mailbox);
        }

        if (!replyAll)
        {
            return (to, []);
        }

        var withoutMe = to.Where(m => !context.IsMine(m)).ToList();
        if (withoutMe.Count > 0)
        {
            to = withoutMe;
        }

        var cc = new List<Mailbox>();
        foreach (var mailbox in original.To.Concat(original.Cc))
        {
            if (!context.IsMine(mailbox) && !to.Exists(m => m.SameAddress(mailbox.Address)))
            {
                AppendUnique(cc, mailbox);
            }
        }

        return (to, cc);
    }

    /// <summary>The alias that received the message: the first of To and Cc that is one of <paramref name="aliases"/>; otherwise <paramref name="defaultSender"/>.</summary>
    public static Mailbox ReplyFromAlias(MessageHeaders original, IReadOnlyList<Mailbox> aliases, Mailbox defaultSender)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(aliases);
        foreach (var recipient in original.To.Concat(original.Cc))
        {
            foreach (var alias in aliases)
            {
                if (alias.SameAddress(recipient.Address))
                {
                    return alias;
                }
            }
        }

        return defaultSender;
    }

    // MARK: - Quote

    private static string QuotedHtml(MessageContent original, string? selection)
    {
        if (selection is not null)
        {
            var fragment = QuotedHtmlSanitizer.Sanitize(selection);
            if (fragment.Trim().Length > 0)
            {
                return fragment;
            }
        }

        if (original.Html is { } html)
        {
            var fragment = QuotedHtmlSanitizer.Sanitize(html);
            if (fragment.Trim().Length > 0)
            {
                return fragment;
            }
        }

        return original.Text is { } text ? HtmlText.PlainTextToHtml(text) : string.Empty;
    }

    private static List<OutgoingInlineImage> QuotedImages(MessageContent original, string quoted)
    {
        var referenced = new HashSet<string>(HtmlText.CidReferences(quoted), StringComparer.Ordinal);
        var result = new List<OutgoingInlineImage>();
        foreach (var image in original.InlineImages)
        {
            if (referenced.Contains(image.ContentId.ToLowerInvariant()) && image.Data.EmbeddedBytes is { Length: > 0 } bytes)
            {
                result.Add(new OutgoingInlineImage(image.ContentId, image.ContentType, image.Filename, bytes));
            }
        }

        return result;
    }

    private static string? OriginalDate(MessageContent original, ComposeContext context) =>
        original.Headers.Date is { } date ? GmailHtml.FormatQuoteDate(date.Unix, context.UtcOffsetSeconds) : null;

    private static Mailbox OriginalSender(MessageContent original) =>
        (original.Headers.From.Count > 0 ? original.Headers.From[0] : null)
        ?? (original.Headers.Sender.Count > 0 ? original.Headers.Sender[0] : null)
        ?? new Mailbox("unknown@invalid");

    // MARK: - Starting points

    private static OutgoingMessage ReplyCore(MessageContent original, ComposeContext context, bool replyAll)
    {
        var recipients = ReplyRecipients(original.Headers, context, replyAll);
        var thread = ThreadHeaders(original.Headers);
        var quoted = QuotedHtml(original, context.Selection);
        var attribution = GmailHtml.Attribution(OriginalDate(original, context), OriginalSender(original));
        var quote = GmailHtml.QuoteBlock(attribution, quoted);
        return new OutgoingMessage(context.From)
        {
            To = recipients.To,
            Cc = recipients.Cc,
            Subject = ReplySubject(original.Subject),
            InReplyTo = thread.InReplyTo,
            References = thread.References,
            Html = EditorHtml(quote, context.Signature),
            InlineImages = QuotedImages(original, quoted),
        };
    }

    public static OutgoingMessage Reply(MessageContent original, ComposeContext context)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(context);
        return ReplyCore(original, context, replyAll: false);
    }

    public static OutgoingMessage ReplyAll(MessageContent original, ComposeContext context)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(context);
        return ReplyCore(original, context, replyAll: true);
    }

    /// <summary>
    /// The original comes in the body after the "Forwarded message" header. The original's attachments are the caller's: it downloads
    /// them and adds them to <c>Attachments</c>.
    /// </summary>
    public static OutgoingMessage Forward(MessageContent original, ComposeContext context)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(context);
        var quoted = QuotedHtml(original, context.Selection);
        var header = new ForwardHeader(
            original.Headers.From.Count > 0 ? original.Headers.From[0] : null, OriginalDate(original, context), original.Subject, original.Headers.To, original.Headers.Cc);
        var block = GmailHtml.ForwardBlock(header, quoted);
        return new OutgoingMessage(context.From)
        {
            Subject = ForwardSubject(original.Subject),
            Html = EditorHtml(block, context.Signature),
            InlineImages = QuotedImages(original, quoted),
        };
    }

    /// <summary>A safe file name for the forward's <c>.eml</c>: the subject without characters file systems reject.</summary>
    public static string EmlFilename(string subject)
    {
        ArgumentNullException.ThrowIfNull(subject);
        const string Forbidden = "/\\:*?\"<>|";
        var mapped = new System.Text.StringBuilder(subject.Length);
        foreach (var rune in subject.EnumerateRunes())
        {
            var isControl = System.Text.Rune.GetUnicodeCategory(rune) == System.Globalization.UnicodeCategory.Control;
            var isForbidden = rune.IsBmp && Forbidden.Contains((char)rune.Value, StringComparison.Ordinal);
            mapped.Append(isControl || isForbidden ? "-" : rune.ToString());
        }

        var cut = TextUtil.Prefix(mapped.ToString().Trim(), 120);
        var dotless = TextUtil.TrimHorizontal(cut).Trim('.');
        var cleaned = TextUtil.TrimHorizontal(dotless);
        return cleaned.Length == 0 ? "message.eml" : $"{cleaned}.eml";
    }

    /// <summary>Forward as attachment: the body has only the signature and the original (<paramref name="raw"/>) goes as <c>message/rfc822</c>.</summary>
    public static OutgoingMessage ForwardAsAttachment(MessageContent original, byte[] raw, ComposeContext context)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(raw);
        ArgumentNullException.ThrowIfNull(context);
        return new OutgoingMessage(context.From)
        {
            Subject = ForwardSubject(original.Subject),
            Html = EditorHtml(null, context.Signature),
            Attachments = [new OutgoingAttachment(EmlFilename(original.Subject), "message/rfc822", raw)],
        };
    }
}
