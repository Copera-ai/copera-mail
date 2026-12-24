using System.Text.Json.Serialization;

namespace GNative.Core.Gmail;

public sealed record MessageHeader
{
    public required string Name { get; init; }

    public required string Value { get; init; }
}

public sealed record MessagePartBody
{
    public string? AttachmentId { get; init; }

    public int? Size { get; init; }

    /// <summary>base64url, as Google sends it.</summary>
    public string? Data { get; init; }

    /// <summary>The bytes behind <see cref="Data"/>.</summary>
    [JsonIgnore]
    public byte[]? DecodedData => Data is null ? null : Base64Url.Decode(Data);
}

public sealed record MessagePart
{
    public string? PartId { get; init; }

    public string? MimeType { get; init; }

    public string? Filename { get; init; }

    public IReadOnlyList<MessageHeader>? Headers { get; init; }

    public MessagePartBody? Body { get; init; }

    public IReadOnlyList<MessagePart>? Parts { get; init; }

    /// <summary>The value of the first header with this name (case-insensitive).</summary>
    public string? Header(string name) =>
        Headers?.FirstOrDefault(header => string.Equals(header.Name, name, StringComparison.OrdinalIgnoreCase))?.Value;
}

public sealed record GmailMessage
{
    public required string Id { get; init; }

    public string? ThreadId { get; init; }

    public IReadOnlyList<string>? LabelIds { get; init; }

    public string? Snippet { get; init; }

    public string? HistoryId { get; init; }

    /// <summary>Milliseconds since the epoch.</summary>
    [JsonConverter(typeof(StringOrNumberInt64Converter))]
    public long? InternalDate { get; init; }

    public int? SizeEstimate { get; init; }

    public MessagePart? Payload { get; init; }

    /// <summary>base64url RFC 822 source (<c>format=raw</c>).</summary>
    public string? Raw { get; init; }

    [JsonIgnore]
    public byte[]? RawData => Raw is null ? null : Base64Url.Decode(Raw);
}

public sealed record MessageRef
{
    public required string Id { get; init; }

    public string? ThreadId { get; init; }
}

public sealed record MessageList
{
    public IReadOnlyList<MessageRef> Messages { get; init; } = [];

    public string? NextPageToken { get; init; }

    public int? ResultSizeEstimate { get; init; }
}

public sealed record ThreadSummary
{
    public required string Id { get; init; }

    public string? Snippet { get; init; }

    public string? HistoryId { get; init; }
}

public sealed record ThreadList
{
    public IReadOnlyList<ThreadSummary> Threads { get; init; } = [];

    public string? NextPageToken { get; init; }

    public int? ResultSizeEstimate { get; init; }
}

public sealed record GmailThread
{
    public required string Id { get; init; }

    public string? HistoryId { get; init; }

    public IReadOnlyList<GmailMessage>? Messages { get; init; }
}

/// <summary>Labels to add and remove; both lists are always written (even empty), keys in alphabetical order.</summary>
public sealed record ModifyLabels
{
    public IReadOnlyList<string> AddLabelIds { get; init; } = [];

    public IReadOnlyList<string> RemoveLabelIds { get; init; } = [];

    public static ModifyLabels Of(IEnumerable<string>? add = null, IEnumerable<string>? remove = null) =>
        new() { AddLabelIds = add?.ToArray() ?? [], RemoveLabelIds = remove?.ToArray() ?? [] };
}

public sealed record GmailProfile
{
    public required string EmailAddress { get; init; }

    public int? MessagesTotal { get; init; }

    public int? ThreadsTotal { get; init; }

    public string? HistoryId { get; init; }
}

public enum MessageFormat
{
    Minimal,
    Full,
    Raw,
    Metadata,
}

public static class MessageFormatExtensions
{
    /// <summary><c>full</c> and <c>raw</c> carry the bodies, and cost three times as much quota.</summary>
    public static bool IsHeavy(this MessageFormat format) => format is MessageFormat.Full or MessageFormat.Raw;

    /// <summary>The value of the <c>format</c> query parameter.</summary>
    public static string Wire(this MessageFormat format) => format switch
    {
        MessageFormat.Minimal => "minimal",
        MessageFormat.Full => "full",
        MessageFormat.Raw => "raw",
        MessageFormat.Metadata => "metadata",
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };
}

/// <summary>Parameters shared by <c>messages.list</c> and <c>threads.list</c>.</summary>
public sealed record ListParams
{
    public string? Query { get; init; }

    public IReadOnlyList<string> LabelIds { get; init; } = [];

    public int? MaxResults { get; init; }

    public string? PageToken { get; init; }

    public bool IncludeSpamTrash { get; init; }

    internal List<KeyValuePair<string, string?>> QueryItems()
    {
        List<KeyValuePair<string, string?>> items = [];
        if (Query is not null)
        {
            items.Add(new("q", Query));
        }

        items.AddRange(LabelIds.Select(label => new KeyValuePair<string, string?>("labelIds", label)));
        if (MaxResults is { } max)
        {
            items.Add(new("maxResults", max.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }

        if (PageToken is not null)
        {
            items.Add(new("pageToken", PageToken));
        }

        if (IncludeSpamTrash)
        {
            items.Add(new("includeSpamTrash", "true"));
        }

        return items;
    }
}
