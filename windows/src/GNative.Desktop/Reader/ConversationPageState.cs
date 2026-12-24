using System.Text.Json;
using System.Text.Json.Serialization;
using GNative.Core.Web;

namespace GNative.Desktop.Reader;

/// <summary>
/// Everything the conversation page draws, as plain data. The page (one WebView2 for the whole conversation, see the WIN-02
/// report) is dumb: every string, date and decision is made here, in testable code, and sent as JSON.
/// </summary>
public sealed record PageState
{
    /// <summary>none, loading, failed or loaded.</summary>
    public string Phase { get; init; } = "none";

    public double Zoom { get; init; } = 1;

    /// <summary>Generation of the conversation: its message documents are served under it. A new one resets the page.</summary>
    public int Gen { get; init; }

    public bool IsDark { get; init; }

    /// <summary>The account colour, <c>#RRGGBB</c>.</summary>
    public string Tint { get; init; } = "#5AA2FF";

    /// <summary>CSS custom properties of the theme (<c>--bg-raised</c>, <c>--text</c> ...), hex values only.</summary>
    public IReadOnlyDictionary<string, string> Vars { get; init; } = new Dictionary<string, string>();

    public PageHeader? Header { get; init; }

    public PageBanner? Banner { get; init; }

    public PageSummary? Summary { get; init; }

    public IReadOnlyList<PageRow> Rows { get; init; } = [];

    public PageReply? Reply { get; init; }

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public string ToJson() => JsonSerializer.Serialize(this, Options);
}

public sealed record PageChip(string Title, string? Color);

public sealed record PageHeader(string Subject, string Account, string Mailbox, IReadOnlyList<PageChip> Labels, string CountText, string? SnoozeText);

/// <summary>The "Code Requested" banner.</summary>
public sealed record PageBanner(string Kind, IReadOnlyList<string> Groups, string? Caption, string Label, string MessageId);

public sealed record PageSegment(string Text, bool Bold);

public sealed record PageSummary(string State, IReadOnlyList<PageSegment> Segments);

public sealed record PageDetail(string Label, string Value);

public sealed record PageThumb(string Id, string Name, string Size, string Data);

public sealed record PageFile(string Id, string Name, string Size, string Icon);

public sealed record PageAttachments(IReadOnlyList<PageThumb> Thumbs, IReadOnlyList<PageFile> Files, string? Summary);

/// <summary>The "Remote images are blocked" strip above a body.</summary>
public sealed record PageRemote(string Text, IReadOnlyList<string> Trackers, bool ShowTrackers, bool ShowLoad);

public sealed record PageRow
{
    /// <summary>message, draft or earlier.</summary>
    public required string Kind { get; init; }

    public required string Id { get; init; }

    /// <summary>card or collapsed (messages only).</summary>
    public string? Display { get; init; }

    /// <summary>solid, dashed or null: the line segment above and below the node.</summary>
    public string? Above { get; init; }

    public string? Below { get; init; }

    public string? Initials { get; init; }

    /// <summary>The avatar is filled (an unread message or one of mine).</summary>
    public bool Filled { get; init; }

    public string? Sender { get; init; }

    public string? SenderEmail { get; init; }

    public string? Snippet { get; init; }

    public string? DateText { get; init; }

    public bool Unread { get; init; }

    public string? Recipients { get; init; }

    public bool DetailsOpen { get; init; }

    public IReadOnlyList<PageDetail>? Details { get; init; }

    public bool Starred { get; init; }

    /// <summary>"View in Light/Dark" applies (the message has HTML).</summary>
    public bool CanLook { get; init; }

    public bool OnPaper { get; init; }

    public bool HasQuote { get; init; }

    public bool QuoteOpen { get; init; }

    public bool CanUnsubscribe { get; init; }

    public bool CanDownload { get; init; }

    public PageAttachments? Attachments { get; init; }

    public PageRemote? Remote { get; init; }

    /// <summary>Index and revision of the message document its frame loads.</summary>
    public int? Doc { get; init; }

    public int? Rev { get; init; }

    public string? Text { get; init; }

    public int? Count { get; init; }

    public string? Participants { get; init; }

    public string? Range { get; init; }
}

public sealed record PageFrom(string Id, string Name, bool Selected);

public sealed record PageReply
{
    /// <summary>The text for the reply box, or null when the page already shows it (so typing never fights a refresh).</summary>
    public string? Text { get; init; }

    public string Placeholder { get; init; } = "Reply…";

    public bool Focused { get; init; }

    public bool All { get; init; }

    public IReadOnlyList<string> Targets { get; init; } = [];

    public IReadOnlyList<string> Suggestions { get; init; } = [];

    public bool ShowSuggestions { get; init; }

    /// <summary>editing, sending or failed.</summary>
    public string Progress { get; init; } = "editing";

    public IReadOnlyList<PageFrom> From { get; init; } = [];

    public string FromName { get; init; } = string.Empty;

    public string? FromTint { get; init; }

    public bool QueuedOffline { get; init; }

    public bool Offline { get; init; }

    public bool ShowRecipients { get; init; }

    public bool IsEmpty { get; init; }

    public string? Above { get; init; }
}
