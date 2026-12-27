namespace GNative.Core.Imap;

/// <summary>
/// What the sync engine needs from Gmail's IMAP side, one call per server round trip. The live implementation runs on the account's
/// MailKit connections; tests plug in an in-memory server. Every call names its mailbox, so callers never depend on which one is selected.
/// Every call takes a token and fails with <see cref="ImapException"/> (or <see cref="OperationCanceledException"/>).
/// </summary>
public interface IGmailServer : IAsyncDisposable
{
    /// <summary>LIST "" "*" (with SPECIAL-USE attributes).</summary>
    Task<IReadOnlyList<ImapListEntry>> ListMailboxesAsync(CancellationToken cancellationToken);

    /// <summary>CREATE: a label (a nested one, "Parent/Child", creates the missing parents).</summary>
    Task CreateMailboxAsync(string mailbox, CancellationToken cancellationToken);

    /// <summary>RENAME: the labels nested under it follow.</summary>
    Task RenameMailboxAsync(string mailbox, string newName, CancellationToken cancellationToken);

    /// <summary>DELETE: the messages stay, they only lose the label.</summary>
    Task DeleteMailboxAsync(string mailbox, CancellationToken cancellationToken);

    /// <summary>SELECT, answering the mailbox's counters (EXISTS, UIDVALIDITY, UIDNEXT, HIGHESTMODSEQ).</summary>
    Task<ImapMailboxStatus> SelectAsync(string mailbox, CancellationToken cancellationToken);

    /// <summary>STATUS (MESSAGES UNSEEN): the exact size of a mailbox, without selecting it.</summary>
    Task<ImapMailboxCounts> StatusAsync(string mailbox, CancellationToken cancellationToken);

    /// <summary>Headers (UID, flags, Gmail ids and labels, date, size and the header fields a list row needs) of the messages in the UID ranges.</summary>
    Task<IReadOnlyList<ImapFetchData>> FetchHeadersAsync(string mailbox, IReadOnlyList<ImapUidRange> uidRanges, CancellationToken cancellationToken);

    /// <summary>UID, flags and labels of the messages changed since <paramref name="modSeq"/> (CONDSTORE).</summary>
    Task<IReadOnlyList<ImapFetchData>> FetchChangesAsync(string mailbox, ulong modSeq, CancellationToken cancellationToken);

    /// <summary>UID, Gmail ids and flags of every message (a Trash or Spam diff, and Drafts).</summary>
    Task<IReadOnlyList<ImapFetchData>> FetchIdentitiesAsync(string mailbox, CancellationToken cancellationToken);

    /// <summary>Every UID of the mailbox, ascending.</summary>
    Task<IReadOnlyList<uint>> GetUidsAsync(string mailbox, CancellationToken cancellationToken);

    /// <summary><c>BODY.PEEK[]</c> of each UID, or only its first <paramref name="prefix"/> bytes. A message the server no longer has is missing from the answer.</summary>
    Task<IReadOnlyDictionary<uint, byte[]>> FetchMessagesAsync(string mailbox, IReadOnlyList<uint> uids, int? prefix, CancellationToken cancellationToken);

    Task UpdateFlagsAsync(string mailbox, IReadOnlyList<uint> uids, ImapStoreMode mode, IReadOnlyList<string> flags, CancellationToken cancellationToken);

    Task UpdateLabelsAsync(string mailbox, IReadOnlyList<uint> uids, ImapStoreMode mode, IReadOnlyList<string> labels, CancellationToken cancellationToken);

    Task<ImapMoveResult> MoveAsync(string mailbox, IReadOnlyList<uint> uids, string destination, CancellationToken cancellationToken);

    Task<ImapAppendResult> AppendAsync(string mailbox, byte[] message, IReadOnlyList<string> flags, DateTimeOffset? internalDate, CancellationToken cancellationToken);

    /// <summary>Marks the messages <c>\Deleted</c> and expunges exactly them.</summary>
    Task DeleteMessagesAsync(string mailbox, IReadOnlyList<uint> uids, CancellationToken cancellationToken);

    /// <summary>UID SEARCH X-GM-RAW.</summary>
    Task<IReadOnlyList<uint>> SearchRawAsync(string mailbox, string query, CancellationToken cancellationToken);

    /// <summary>UID SEARCH X-GM-MSGID (the decimal id).</summary>
    Task<IReadOnlyList<uint>> SearchMessageIdAsync(string mailbox, ulong gmMessageId, CancellationToken cancellationToken);

    /// <summary>
    /// IDLE on the mailbox: <paramref name="onEvent"/> runs for each EXISTS / EXPUNGE / FETCH the server reports. Completes when
    /// <paramref name="cancellationToken"/> is cancelled and fails with <see cref="ImapException"/> when the connection drops.
    /// </summary>
    Task IdleAsync(string mailbox, Action<ImapEvent> onEvent, CancellationToken cancellationToken);

    /// <summary>Closes the connections (the next call reconnects).</summary>
    Task CloseAsync();
}

/// <summary>What the engine needs from the submission server.</summary>
public interface IMailSubmitting
{
    Task SendAsync(string sender, IReadOnlyList<string> recipients, byte[] data, CancellationToken cancellationToken);
}
