namespace GNative.Core.Mime;

/// <summary>The headers the app uses (reading, replying, forwarding).</summary>
public sealed record MessageHeaders
{
    /// <summary><c>Message-ID</c> without the angle brackets.</summary>
    public string? MessageId { get; init; }

    public IReadOnlyList<string> InReplyTo { get; init; } = [];

    /// <summary><c>References</c>, oldest first.</summary>
    public IReadOnlyList<string> References { get; init; } = [];

    public string? Subject { get; init; }

    public IReadOnlyList<Mailbox> From { get; init; } = [];

    public IReadOnlyList<Mailbox> Sender { get; init; } = [];

    public IReadOnlyList<Mailbox> ReplyTo { get; init; } = [];

    public IReadOnlyList<Mailbox> To { get; init; } = [];

    public IReadOnlyList<Mailbox> Cc { get; init; } = [];

    public IReadOnlyList<Mailbox> Bcc { get; init; } = [];

    public MessageDate? Date { get; init; }

    /// <summary>Raw <c>List-Id</c>, unfolded.</summary>
    public string? ListId { get; init; }

    /// <summary>Raw <c>List-Unsubscribe</c> (RFC 2369).</summary>
    public string? ListUnsubscribe { get; init; }

    /// <summary>Raw <c>List-Unsubscribe-Post</c> (RFC 8058).</summary>
    public string? ListUnsubscribePost { get; init; }
}

/// <summary>Where the bytes of an inline image are: embedded, or to be downloaded with Gmail's <c>attachments.get</c>.</summary>
public sealed record ImageData
{
    private ImageData()
    {
    }

    /// <summary>The bytes, when embedded.</summary>
    public byte[]? EmbeddedBytes { get; private init; }

    /// <summary>Gmail's attachment id, when remote.</summary>
    public string? RemoteAttachmentId { get; private init; }

    public bool IsEmbedded => EmbeddedBytes is not null;

    public static ImageData Embedded(byte[] bytes) => new() { EmbeddedBytes = bytes };

    public static ImageData Remote(string attachmentId) => new() { RemoteAttachmentId = attachmentId };

    public bool Equals(ImageData? other) =>
        other is not null
        && RemoteAttachmentId == other.RemoteAttachmentId
        && (EmbeddedBytes is null ? other.EmbeddedBytes is null : other.EmbeddedBytes is not null && EmbeddedBytes.AsSpan().SequenceEqual(other.EmbeddedBytes));

    public override int GetHashCode() => HashCode.Combine(RemoteAttachmentId, EmbeddedBytes?.Length);
}

/// <summary>An image the HTML references with <c>cid:</c>.</summary>
/// <param name="ContentId"><c>Content-ID</c> without brackets: what follows <c>cid:</c> in the HTML.</param>
/// <param name="ContentType">The part's media type.</param>
/// <param name="Filename">The file name, when named.</param>
/// <param name="Size">Decoded size in bytes.</param>
/// <param name="PartId">Gmail-style part id.</param>
/// <param name="Data">Where the bytes are.</param>
public sealed record InlineImage(string ContentId, string ContentType, string? Filename, int Size, string PartId, ImageData Data);

public enum Disposition
{
    Attachment,
    Inline,
    Unspecified,
}

/// <summary>Attachment metadata (the content stays out, so 25 MB files are not duplicated in memory).</summary>
/// <param name="PartId">Gmail's scheme: <c>""</c> is the root, <c>"0"</c> its first child, <c>"1.0"</c> the first child of the second child. Feeds <c>ExtractPart</c>.</param>
/// <param name="Filename">The file name, when named.</param>
/// <param name="ContentType">The part's media type.</param>
/// <param name="Size">Decoded size in bytes.</param>
/// <param name="Disposition">How the sender marked the part.</param>
/// <param name="ContentId">The Content-ID, without brackets.</param>
/// <param name="AttachmentId">Gmail's <c>attachmentId</c> (only on messages read from the <c>full</c> format).</param>
public sealed record Attachment(
    string PartId, string? Filename, string ContentType, int Size, Disposition Disposition, string? ContentId, string? AttachmentId)
{
    /// <summary>Name to show: the file name, or one made from the type.</summary>
    public string DisplayName
    {
        get
        {
            if (!string.IsNullOrEmpty(Filename))
            {
                return Filename;
            }

            var pieces = TextUtil.SplitNonEmpty(ContentType, '/');
            return "attachment." + (pieces.Count > 0 ? pieces[^1] : "file");
        }
    }

    public bool IsImage => ContentType.StartsWith("image/", StringComparison.Ordinal);
}

/// <summary>A <c>text/calendar</c> part (invite, reply, cancellation).</summary>
/// <param name="PartId">Gmail-style part id.</param>
/// <param name="Method">The <c>method</c> parameter in upper case.</param>
/// <param name="Text">The iCalendar text.</param>
/// <param name="Filename">The file name, when named.</param>
public sealed record CalendarPart(string PartId, string? Method, string Text, string? Filename)
{
    /// <summary>The basic invite fields (title, when, organizer).</summary>
    public CalendarInvite? Invite => CalendarInvite.Parse(Text);
}

/// <summary>A message read and normalized; identical for <c>raw</c> and <c>full</c>.</summary>
public sealed record MessageContent
{
    public MessageHeaders Headers { get; init; } = new();

    public string? Text { get; init; }

    public string? Html { get; init; }

    public IReadOnlyList<InlineImage> InlineImages { get; init; } = [];

    public IReadOnlyList<Attachment> Attachments { get; init; } = [];

    public IReadOnlyList<CalendarPart> Calendars { get; init; } = [];

    public string Subject => Headers.Subject ?? string.Empty;

    /// <summary>The body as text: <c>text/plain</c> if there is one, else the HTML converted. Empty without a body.</summary>
    public string PlainText
    {
        get
        {
            if (Text is { } text && text.Trim().Length > 0)
            {
                return text;
            }

            return Html is { } html ? HtmlText.ToText(html) : string.Empty;
        }
    }

    public bool HasAttachments => Attachments.Count > 0;

    /// <summary>The body for full-text search: plain text (or the HTML converted) with no limit.</summary>
    public string SearchText => PlainText;

    /// <summary>The attachments the UI lists: everything that is not an inline image the HTML shows.</summary>
    public IReadOnlyList<Attachment> ListedAttachments => Attachments;

    /// <summary>The login code or magic link in the message, if any.</summary>
    public LoginCode? LoginCode
    {
        get
        {
            var links = new List<Uri>();
            if (Html is { } html)
            {
                foreach (var link in HtmlText.Links(html))
                {
                    if (Uri.TryCreate(link, UriKind.Absolute, out var uri))
                    {
                        links.Add(uri);
                    }
                }
            }

            return LoginCodeDetector.Detect(Subject, PlainText, links, Headers.From.Count > 0 ? Headers.From[0].Address : null);
        }
    }

    /// <summary>The inline image with this Content-ID (brackets and case ignored).</summary>
    public InlineImage? FindInlineImage(string contentId)
    {
        ArgumentNullException.ThrowIfNull(contentId);
        var wanted = contentId.Trim('<', '>', ' ', '\t', '\r', '\n');
        return InlineImages.FirstOrDefault(i => string.Equals(i.ContentId, wanted, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// One-line preview for the list: quoted lines (<c>&gt;</c>) and the signature are skipped, whitespace collapsed,
    /// at most <paramref name="limit"/> characters.
    /// </summary>
    public string Snippet(int limit = 200)
    {
        var kept = new List<string>();
        foreach (var line in TextUtil.SplitNonEmpty(PlainText, '\n'))
        {
            var trimmed = TextUtil.TrimHorizontal(line);
            if (trimmed.StartsWith('>'))
            {
                continue;
            }

            if (trimmed == "--")
            {
                break;
            }

            if (trimmed.Length > 0)
            {
                kept.Add(line);
            }
        }

        return TextUtil.Prefix(TextUtil.CollapseWhitespace(string.Join(' ', kept)), limit);
    }
}
