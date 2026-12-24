namespace GNative.Core.Search;

public enum FolderKind
{
    Inbox,
    Sent,
    Drafts,
    Trash,
    Spam,
    Starred,
    Snoozed,
    Important,
    Chats,
    Scheduled,
    Anywhere,
    Other,
}

/// <summary>A value of <c>in:</c>: a known folder, or the text as typed (Gmail decides what to do with it).</summary>
public readonly record struct Folder
{
    private static readonly (string Text, FolderKind Kind)[] Known =
    [
        ("inbox", FolderKind.Inbox), ("sent", FolderKind.Sent), ("drafts", FolderKind.Drafts), ("trash", FolderKind.Trash),
        ("spam", FolderKind.Spam), ("starred", FolderKind.Starred), ("snoozed", FolderKind.Snoozed), ("important", FolderKind.Important),
        ("chats", FolderKind.Chats), ("scheduled", FolderKind.Scheduled), ("anywhere", FolderKind.Anywhere),
    ];

    private Folder(FolderKind kind, string? other)
    {
        Kind = kind;
        OtherText = other;
    }

    public static Folder Inbox => new(FolderKind.Inbox, null);

    public static Folder Sent => new(FolderKind.Sent, null);

    public static Folder Trash => new(FolderKind.Trash, null);

    public static Folder Anywhere => new(FolderKind.Anywhere, null);

    public FolderKind Kind { get; }

    public string? OtherText { get; }

    public bool IsKnown => OtherText is null;

    /// <summary>The value as Gmail writes it.</summary>
    public string Text => Keywords.Text(Kind, OtherText, Known);

    public static Folder Of(FolderKind kind) => new(kind, null);

    public static Folder Other(string text) => new(FolderKind.Other, text);

    public static Folder Parse(string text)
    {
        var (kind, other) = Keywords.Parse(text, Known, FolderKind.Other);
        return new Folder(kind, other);
    }
}

public enum FlagKind
{
    Unread,
    Read,
    Starred,
    Important,
    Snoozed,
    Muted,
    Chat,
    Other,
}

/// <summary>A value of <c>is:</c>.</summary>
public readonly record struct Flag
{
    private static readonly (string Text, FlagKind Kind)[] Known =
    [
        ("unread", FlagKind.Unread), ("read", FlagKind.Read), ("starred", FlagKind.Starred), ("important", FlagKind.Important),
        ("snoozed", FlagKind.Snoozed), ("muted", FlagKind.Muted), ("chat", FlagKind.Chat),
    ];

    private Flag(FlagKind kind, string? other)
    {
        Kind = kind;
        OtherText = other;
    }

    public static Flag Unread => new(FlagKind.Unread, null);

    public FlagKind Kind { get; }

    public string? OtherText { get; }

    public bool IsKnown => OtherText is null;

    public string Text => Keywords.Text(Kind, OtherText, Known);

    public static Flag Of(FlagKind kind) => new(kind, null);

    public static Flag Other(string text) => new(FlagKind.Other, text);

    public static Flag Parse(string text)
    {
        var (kind, other) = Keywords.Parse(text, Known, FlagKind.Other);
        return new Flag(kind, other);
    }
}

public enum HasKindValue
{
    Attachment,
    Drive,
    Document,
    Spreadsheet,
    Presentation,
    Youtube,
    UserLabels,
    NoUserLabels,
    Other,
}

/// <summary>A value of <c>has:</c>.</summary>
public readonly record struct HasKind
{
    private static readonly (string Text, HasKindValue Kind)[] Known =
    [
        ("attachment", HasKindValue.Attachment), ("drive", HasKindValue.Drive), ("document", HasKindValue.Document),
        ("spreadsheet", HasKindValue.Spreadsheet), ("presentation", HasKindValue.Presentation), ("youtube", HasKindValue.Youtube),
        ("userlabels", HasKindValue.UserLabels), ("nouserlabels", HasKindValue.NoUserLabels),
    ];

    private HasKind(HasKindValue kind, string? other)
    {
        Kind = kind;
        OtherText = other;
    }

    public static HasKind Attachment => new(HasKindValue.Attachment, null);

    public HasKindValue Kind { get; }

    public string? OtherText { get; }

    public bool IsKnown => OtherText is null;

    public string Text => Keywords.Text(Kind, OtherText, Known);

    public static HasKind Of(HasKindValue kind) => new(kind, null);

    public static HasKind Other(string text) => new(HasKindValue.Other, text);

    public static HasKind Parse(string text)
    {
        var (kind, other) = Keywords.Parse(text, Known, HasKindValue.Other);
        return new HasKind(kind, other);
    }
}

public enum CategoryKind
{
    Primary,
    Social,
    Promotions,
    Updates,
    Forums,
    Reservations,
    Purchases,
    Other,
}

/// <summary>A value of <c>category:</c>.</summary>
public readonly record struct Category
{
    private static readonly (string Text, CategoryKind Kind)[] Known =
    [
        ("primary", CategoryKind.Primary), ("social", CategoryKind.Social), ("promotions", CategoryKind.Promotions),
        ("updates", CategoryKind.Updates), ("forums", CategoryKind.Forums), ("reservations", CategoryKind.Reservations),
        ("purchases", CategoryKind.Purchases),
    ];

    private Category(CategoryKind kind, string? other)
    {
        Kind = kind;
        OtherText = other;
    }

    public static Category Promotions => new(CategoryKind.Promotions, null);

    public CategoryKind Kind { get; }

    public string? OtherText { get; }

    public bool IsKnown => OtherText is null;

    public string Text => Keywords.Text(Kind, OtherText, Known);

    public static Category Of(CategoryKind kind) => new(kind, null);

    public static Category Other(string text) => new(CategoryKind.Other, text);

    public static Category Parse(string text)
    {
        var (kind, other) = Keywords.Parse(text, Known, CategoryKind.Other);
        return new Category(kind, other);
    }
}
