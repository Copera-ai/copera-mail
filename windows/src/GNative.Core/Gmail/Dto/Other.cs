namespace GNative.Core.Gmail;

public sealed record GmailDraft
{
    public required string Id { get; init; }

    public GmailMessage? Message { get; init; }
}

public sealed record DraftList
{
    public IReadOnlyList<GmailDraft> Drafts { get; init; } = [];

    public string? NextPageToken { get; init; }
}

public enum HistoryType
{
    MessageAdded,
    MessageDeleted,
    LabelAdded,
    LabelRemoved,
}

public static class HistoryTypeExtensions
{
    public static IReadOnlyList<HistoryType> All { get; } = [HistoryType.MessageAdded, HistoryType.MessageDeleted, HistoryType.LabelAdded, HistoryType.LabelRemoved];

    /// <summary>The value of the <c>historyTypes</c> query parameter.</summary>
    public static string Wire(this HistoryType type) => type switch
    {
        HistoryType.MessageAdded => "messageAdded",
        HistoryType.MessageDeleted => "messageDeleted",
        HistoryType.LabelAdded => "labelAdded",
        HistoryType.LabelRemoved => "labelRemoved",
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };
}

public sealed record HistoryMessage
{
    public required MessageRef Message { get; init; }
}

public sealed record HistoryLabelChange
{
    public required MessageRef Message { get; init; }

    public IReadOnlyList<string>? LabelIds { get; init; }
}

public sealed record HistoryRecord
{
    public required string Id { get; init; }

    public IReadOnlyList<HistoryMessage>? MessagesAdded { get; init; }

    public IReadOnlyList<HistoryMessage>? MessagesDeleted { get; init; }

    public IReadOnlyList<HistoryLabelChange>? LabelsAdded { get; init; }

    public IReadOnlyList<HistoryLabelChange>? LabelsRemoved { get; init; }
}

public sealed record HistoryPage
{
    public IReadOnlyList<HistoryRecord> History { get; init; } = [];

    public string? NextPageToken { get; init; }

    public string? HistoryId { get; init; }
}

public sealed record HistoryParams
{
    public int? MaxResults { get; init; }

    public string? PageToken { get; init; }

    public string? LabelId { get; init; }

    public IReadOnlyList<HistoryType> HistoryTypes { get; init; } = [];

    /// <summary>500 per page and all four record types, as the incremental sync asks.</summary>
    public static HistoryParams ForSync { get; } = new() { MaxResults = 500, HistoryTypes = HistoryTypeExtensions.All };
}

/// <summary>Properties are declared in alphabetical order: the JSON keys come out sorted, as the Swift client writes them.</summary>
public sealed record LabelColor
{
    public required string BackgroundColor { get; init; }

    public required string TextColor { get; init; }
}

public sealed record GmailLabel
{
    public LabelColor? Color { get; init; }

    public string? Id { get; init; }

    public string? LabelListVisibility { get; init; }

    public string? MessageListVisibility { get; init; }

    public int? MessagesTotal { get; init; }

    public int? MessagesUnread { get; init; }

    public required string Name { get; init; }

    public int? ThreadsTotal { get; init; }

    public int? ThreadsUnread { get; init; }

    public string? Type { get; init; }
}

internal sealed record LabelList
{
    public IReadOnlyList<GmailLabel> Labels { get; init; } = [];
}

public sealed record FilterCriteria
{
    public bool? HasAttachment { get; init; }

    public string? From { get; init; }

    public string? NegatedQuery { get; init; }

    public string? Query { get; init; }

    public int? Size { get; init; }

    public string? SizeComparison { get; init; }

    public string? Subject { get; init; }

    public string? To { get; init; }
}

public sealed record FilterAction
{
    public IReadOnlyList<string>? AddLabelIds { get; init; }

    public string? Forward { get; init; }

    public IReadOnlyList<string>? RemoveLabelIds { get; init; }
}

public sealed record GmailFilter
{
    public FilterAction? Action { get; init; }

    public FilterCriteria? Criteria { get; init; }

    public string? Id { get; init; }
}

internal sealed record FilterList
{
    public IReadOnlyList<GmailFilter> Filter { get; init; } = [];
}

public sealed record SendAs
{
    public required string SendAsEmail { get; init; }

    public string? DisplayName { get; init; }

    public string? ReplyToAddress { get; init; }

    public string? Signature { get; init; }

    public bool? IsPrimary { get; init; }

    public bool? IsDefault { get; init; }

    public string? VerificationStatus { get; init; }
}

internal sealed record SendAsList
{
    public IReadOnlyList<SendAs> SendAs { get; init; } = [];
}

public sealed record WatchRequest
{
    public string? LabelFilterAction { get; init; }

    public IReadOnlyList<string>? LabelIds { get; init; }

    public required string TopicName { get; init; }
}

public sealed record WatchResponse
{
    public required string HistoryId { get; init; }

    /// <summary>Milliseconds since the epoch, as a string on the wire.</summary>
    public string? Expiration { get; init; }
}

public sealed record ContactName
{
    public string? DisplayName { get; init; }
}

public sealed record ContactEmail
{
    public string? Value { get; init; }
}

public sealed record ContactPhoto
{
    public string? Url { get; init; }
}

public sealed record Contact
{
    public required string ResourceName { get; init; }

    public IReadOnlyList<ContactName>? Names { get; init; }

    public IReadOnlyList<ContactEmail>? EmailAddresses { get; init; }

    public IReadOnlyList<ContactPhoto>? Photos { get; init; }
}

public sealed record ContactsPage(IReadOnlyList<Contact> Contacts, string? NextPageToken, string? NextSyncToken);
