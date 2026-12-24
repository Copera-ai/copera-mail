namespace GNative.Core.Mime;

/// <summary>What a part carries after reading.</summary>
internal readonly record struct PartData(string? Text, byte[]? Bytes)
{
    public static PartData None => default;

    public static PartData FromText(string text) => new(text, null);

    public static PartData FromBytes(byte[] bytes) => new(null, bytes);
}

/// <summary>Internal part tree shared by the <c>raw</c> and <c>full</c> readers; <c>Classify</c> decides what each part is.</summary>
internal sealed class Part
{
    /// <summary>Deepest <c>multipart/*</c> nesting the reader walks; beyond it the part becomes a leaf (a hostile message must not exhaust the stack).</summary>
    public const int MaxDepth = 64;

    public string Id { get; set; } = string.Empty;

    /// <summary><c>type/subtype</c> in lower case.</summary>
    public string ContentType { get; set; } = "text/plain";

    public List<(string Name, string Value)> Params { get; set; } = [];

    public Disposition Disposition { get; set; } = Disposition.Unspecified;

    public string? Filename { get; set; }

    public string? ContentId { get; set; }

    public int Size { get; set; }

    public PartData Data { get; set; }

    public string? AttachmentId { get; set; }

    public List<Part> Children { get; } = [];

    /// <summary>Raw reader only: where the body is in the source (start and end offsets).</summary>
    public (int Start, int End)? RawBody { get; set; }

    /// <summary>Raw reader only: how the body is transfer-encoded.</summary>
    public string TransferEncoding { get; set; } = "7bit";

    public string MainType
    {
        get
        {
            var slash = ContentType.IndexOf('/', StringComparison.Ordinal);
            return slash < 0 ? ContentType : ContentType[..slash];
        }
    }

    public string SubType
    {
        get
        {
            var slash = ContentType.IndexOf('/', StringComparison.Ordinal);
            if (slash < 0)
            {
                return string.Empty;
            }

            var rest = ContentType[(slash + 1)..];
            var next = rest.IndexOf('/', StringComparison.Ordinal);
            return next < 0 ? rest : rest[..next];
        }
    }

    public bool IsMultipart => MainType == "multipart";

    public string? Param(string name)
    {
        foreach (var (n, v) in Params)
        {
            if (n == name)
            {
                return v;
            }
        }

        return null;
    }

    /// <summary>Part id of the <paramref name="index"/>-th child of <paramref name="parent"/> (Gmail's scheme).</summary>
    public static string ChildId(string parent, int index) =>
        parent.Length == 0 ? index.ToString(System.Globalization.CultureInfo.InvariantCulture) : $"{parent}.{index}";
}

internal sealed class Classified
{
    public string? Text { get; set; }

    public string? Html { get; set; }

    public List<InlineImage> InlineImages { get; } = [];

    public List<Attachment> Attachments { get; } = [];

    public List<CalendarPart> Calendars { get; } = [];
}

/// <summary>Decides what each leaf is.</summary>
/// <remarks>
/// Rules: <c>multipart/*</c> are containers, walked in order; <c>text/plain</c> and <c>text/html</c> are body unless marked attachment,
/// or named and not first in the container; <c>text/calendar</c> goes to calendars (and to attachments when it comes as a file);
/// a part whose Content-ID the HTML references with <c>cid:</c> is an inline image, otherwise an attachment;
/// <c>text/x-amp-html</c> is dropped.
/// </remarks>
internal static class PartClassifier
{
    public static Classified Classify(Part root)
    {
        var texts = new List<string>();
        var htmls = new List<string>();
        var leaves = new List<Part>();
        var calendars = new List<Part>();

        void Leaf(Part part, bool firstInContainer)
        {
            var attached = part.Disposition == Disposition.Attachment;
            var named = part.Filename is not null;
            var bodyAllowed = !attached && (!named || firstInContainer);
            switch (part.MainType, part.SubType)
            {
                case ("text", "calendar"):
                    calendars.Add(part);
                    if (attached || named)
                    {
                        leaves.Add(part);
                    }

                    break;
                case ("text", "x-amp-html"):
                    break;
                case ("text", "plain") when bodyAllowed:
                    if (part.Data.Text is { } text)
                    {
                        texts.Add(text);
                    }
                    else
                    {
                        leaves.Add(part);
                    }

                    break;
                case ("text", "html") when bodyAllowed:
                    if (part.Data.Text is { } html)
                    {
                        htmls.Add(html);
                    }
                    else
                    {
                        leaves.Add(part);
                    }

                    break;
                default:
                    leaves.Add(part);
                    break;
            }
        }

        void Walk(Part part, bool firstInContainer, int depth)
        {
            if (part.IsMultipart && depth < Part.MaxDepth)
            {
                for (var index = 0; index < part.Children.Count; index++)
                {
                    Walk(part.Children[index], index == 0, depth + 1);
                }

                return;
            }

            Leaf(part, firstInContainer);
        }

        Walk(root, firstInContainer: true, depth: 0);

        var result = new Classified
        {
            Text = texts.Count == 0 ? null : string.Join("\n\n", texts),
            Html = htmls.Count == 0 ? null : string.Join('\n', htmls),
        };
        var referenced = result.Html is null ? [] : new HashSet<string>(HtmlText.CidReferences(result.Html), StringComparer.Ordinal);

        foreach (var part in leaves)
        {
            if (part.ContentId is { } cid && referenced.Contains(cid.ToLowerInvariant()))
            {
                ImageData data;
                if (part.Data.Bytes is { } bytes)
                {
                    data = ImageData.Embedded(bytes);
                }
                else if (part.Data.Text is { } text)
                {
                    data = ImageData.Embedded(System.Text.Encoding.UTF8.GetBytes(text));
                }
                else if (part.AttachmentId is { } id)
                {
                    data = ImageData.Remote(id);
                }
                else
                {
                    data = ImageData.Embedded([]);
                }

                result.InlineImages.Add(new InlineImage(cid, part.ContentType, part.Filename, part.Size, part.Id, data));
            }
            else
            {
                result.Attachments.Add(new Attachment(
                    part.Id, part.Filename, part.ContentType, part.Size, part.Disposition, part.ContentId, part.AttachmentId));
            }
        }

        foreach (var part in calendars)
        {
            var text = part.Data.Text ?? (part.Data.Bytes is { } b ? TextUtil.LossyUtf8(b) : string.Empty);
            result.Calendars.Add(new CalendarPart(part.Id, part.Param("method")?.ToUpperInvariant(), text, part.Filename));
        }

        return result;
    }
}
