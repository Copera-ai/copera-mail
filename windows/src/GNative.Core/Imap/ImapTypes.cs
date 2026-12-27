namespace GNative.Core.Imap;

/// <summary>What the server answered for a failed IMAP operation, in the terms the engine reacts to.</summary>
public enum ImapErrorKind
{
    /// <summary>The server refused the credentials (usually <c>[AUTHENTICATIONFAILED]</c>).</summary>
    AuthenticationFailed,

    /// <summary>Transport trouble: could not connect, TLS failure, the peer closed the connection.</summary>
    Connection,

    /// <summary>A command or the connection attempt did not finish in time.</summary>
    Timeout,

    /// <summary>The server sent something the client cannot make sense of.</summary>
    ProtocolViolation,

    /// <summary>A tagged NO or BAD for a command.</summary>
    CommandFailed,
}

/// <summary>The response code of a refused command, when it carries one.</summary>
public enum ImapFailureCode
{
    None,
    Unavailable,
    AuthenticationFailed,
    AuthorizationFailed,
    AlreadyExists,
    NonExistent,
    Other,
}

/// <summary>
/// A typed IMAP failure. <see cref="Exception.Message"/> names only the kind (it may be logged); the server's own wording, which can
/// quote the mailbox, is in <see cref="ServerText"/> and never goes to a log.
/// </summary>
public sealed class ImapException : Exception
{
    public ImapException(ImapErrorKind kind, ImapFailureCode code = ImapFailureCode.None, string serverText = "", Exception? inner = null)
        : base(DescribeKind(kind), inner)
    {
        Kind = kind;
        Code = code;
        ServerText = serverText;
    }

    public ImapErrorKind Kind { get; }

    public ImapFailureCode Code { get; }

    public string ServerText { get; }

    private static string DescribeKind(ImapErrorKind kind) => kind switch
    {
        ImapErrorKind.AuthenticationFailed => "imap: authentication failed",
        ImapErrorKind.Connection => "imap: connection",
        ImapErrorKind.Timeout => "imap: timeout",
        ImapErrorKind.ProtocolViolation => "imap: protocol violation",
        _ => "imap: command failed",
    };
}

/// <summary>One mailbox of <c>LIST "" "*"</c>, with its attributes (<c>\All</c>, <c>\Trash</c>, <c>\Noselect</c>...).</summary>
public sealed record ImapListEntry(string Name, IReadOnlyList<string> Attributes)
{
    public bool Has(string attribute) => Attributes.Any(item => string.Equals(item, attribute, StringComparison.OrdinalIgnoreCase));
}

/// <summary>The counters a SELECT answers with.</summary>
public sealed record ImapMailboxStatus(int Exists, uint? UidValidity, uint? UidNext, ulong? HighestModSeq);

/// <summary>What STATUS answered for a mailbox: its size and its unseen messages (a count the server left out is <c>null</c>).</summary>
public sealed record ImapMailboxCounts(int? Messages, int? Unseen);

/// <summary>What one message's FETCH carried. Absent items are <c>null</c>.</summary>
public sealed record ImapFetchData
{
    public uint? Uid { get; init; }

    /// <summary>System flags as the server writes them (<c>\Seen</c>, <c>\Flagged</c>, <c>\Draft</c>...).</summary>
    public IReadOnlyList<string>? Flags { get; init; }

    /// <summary><c>X-GM-LABELS</c>, system ones with their backslash (<c>\Inbox</c>).</summary>
    public IReadOnlyList<string>? Labels { get; init; }

    public ulong? GmMsgId { get; init; }

    public ulong? GmThreadId { get; init; }

    public DateTimeOffset? InternalDate { get; init; }

    public int? Size { get; init; }

    /// <summary>The requested header fields as RFC 5322 header bytes.</summary>
    public byte[]? HeaderFields { get; init; }

    /// <summary>From the <c>BODYSTRUCTURE</c>, when it was fetched (<c>null</c> otherwise).</summary>
    public bool? HasAttachments { get; init; }

    public string? GmMsgIdHex => GmMsgId?.ToString("x", System.Globalization.CultureInfo.InvariantCulture);

    public string? GmThreadIdHex => GmThreadId?.ToString("x", System.Globalization.CultureInfo.InvariantCulture);
}

public enum ImapStoreMode
{
    Add,
    Remove,
}

/// <summary>What UID MOVE answered: the UIDs the messages got in the destination (UIDPLUS).</summary>
public sealed record ImapMoveResult(IReadOnlyList<uint> DestinationUids);

/// <summary>What APPEND answered: the UID of the new message, when the server says (UIDPLUS).</summary>
public sealed record ImapAppendResult(uint? Uid);

public enum ImapEventKind
{
    Exists,
    Expunge,
    Fetch,
    Recent,
}

/// <summary>An unsolicited change IDLE reports.</summary>
public sealed record ImapEvent(ImapEventKind Kind);

/// <summary>A run of UIDs. <see cref="Last"/> <see cref="uint.MaxValue"/> means <c>*</c> (the highest UID of the mailbox).</summary>
public readonly record struct ImapUidRange(uint First, uint Last)
{
    public static ImapUidRange From(uint first) => new(first, uint.MaxValue);

    public bool IsOpenEnded => Last == uint.MaxValue;

    /// <summary>The ranges of an ascending-or-not list of UIDs, adjacent UIDs merged.</summary>
    public static IReadOnlyList<ImapUidRange> Compress(IEnumerable<uint> uids)
    {
        var sorted = uids.Distinct().Order().ToList();
        var ranges = new List<ImapUidRange>();
        foreach (var uid in sorted)
        {
            if (ranges.Count > 0 && ranges[^1].Last != uint.MaxValue && ranges[^1].Last + 1 == uid)
            {
                ranges[^1] = ranges[^1] with { Last = uid };
            }
            else
            {
                ranges.Add(new ImapUidRange(uid, uid));
            }
        }

        return ranges;
    }

    /// <summary>The UIDs of <paramref name="uids"/> cut into groups of at most <paramref name="size"/>, each as ranges (the unit of one FETCH).</summary>
    public static IReadOnlyList<IReadOnlyList<ImapUidRange>> Chunks(IEnumerable<uint> uids, int size)
    {
        var sorted = uids.Distinct().Order().ToList();
        var result = new List<IReadOnlyList<ImapUidRange>>();
        for (var start = 0; start < sorted.Count; start += size)
        {
            result.Add(Compress(sorted.Skip(start).Take(size)));
        }

        return result;
    }

    public override string ToString() => IsOpenEnded ? First + ":*" : First == Last ? First.ToString(System.Globalization.CultureInfo.InvariantCulture) : First + ":" + Last;
}
