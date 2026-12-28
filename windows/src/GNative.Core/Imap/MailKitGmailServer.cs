using System.Globalization;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using MimeKit;

namespace GNative.Core.Imap;

/// <summary>
/// <see cref="IGmailServer"/> over MailKit: one command connection (serialised, reconnecting on demand) and one IDLE connection
/// per account. A refused password is terminal: every later call fails the same way without touching the network, until
/// <see cref="ResetAuthentication"/> (the password was updated).
/// </summary>
public sealed class MailKitGmailServer : IGmailServer
{
    /// <summary>The header fields a list row needs.</summary>
    internal static readonly string[] HeaderFieldNames =
        ["From", "To", "Cc", "Reply-To", "Subject", "Date", "Message-ID", "In-Reply-To", "References", "List-Id"];

    /// <summary>IDLE is restarted this often (servers drop idle clients after about half an hour).</summary>
    internal static readonly TimeSpan IdleRestart = TimeSpan.FromMinutes(25);

    private const MessageSummaryItems HeaderItems =
        MessageSummaryItems.UniqueId | MessageSummaryItems.Flags | MessageSummaryItems.InternalDate | MessageSummaryItems.Size
        | MessageSummaryItems.GMailMessageId | MessageSummaryItems.GMailThreadId | MessageSummaryItems.GMailLabels | MessageSummaryItems.BodyStructure;

    private readonly ImapEndpoint _endpoint;
    private readonly string _email;
    private readonly Func<string> _password;
    private readonly TimeSpan _operationTimeout;
    private readonly PriorityGate _gate = new();
    private readonly object _stateGate = new();
    private ImapClient? _command;
    private ImapException? _authFailure;
    private bool _disposed;

    /// <param name="endpoint">The IMAP server.</param>
    /// <param name="email">The login name (the account address).</param>
    /// <param name="password">Reads the app password each time a connection is opened (it may be updated meanwhile).</param>
    /// <param name="operationTimeout">The longest a connection waits for the server before the call fails with a timeout.</param>
    public MailKitGmailServer(ImapEndpoint endpoint, string email, Func<string> password, TimeSpan? operationTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(email);
        ArgumentNullException.ThrowIfNull(password);
        _endpoint = endpoint;
        _email = email;
        _password = password;
        _operationTimeout = operationTimeout ?? TimeSpan.FromSeconds(60);
    }

    /// <summary>The password was changed: the next call logs in again.</summary>
    public void ResetAuthentication()
    {
        lock (_stateGate)
        {
            _authFailure = null;
        }
    }

    // MARK: Connections

    private async Task<ImapClient> OpenClientAsync(bool compress, CancellationToken cancellationToken)
    {
        ThrowIfRefused();
        var client = new ImapClient { Timeout = checked((int)_operationTimeout.TotalMilliseconds), CheckCertificateRevocation = _endpoint.CheckRevocation };
        try
        {
            await client.ConnectAsync(_endpoint.Host, _endpoint.Port, _endpoint.Security, cancellationToken).ConfigureAwait(false);
            await client.AuthenticateAsync(_email, _password(), cancellationToken).ConfigureAwait(false);
            if (compress && client.Capabilities.Contains(ImapCapability.Compress))
            {
                try
                {
                    await client.CompressAsync(cancellationToken).ConfigureAwait(false);
                }
#pragma warning disable CA1031 // Compression is an optimisation: a server that refuses it is used as it is.
                catch (Exception error) when (error is ImapCommandException)
#pragma warning restore CA1031
                {
                    // Not compressed; everything else works the same.
                }
            }

            return client;
        }
        catch (Exception error)
        {
            client.Dispose();
            var translated = ImapErrors.Translate(error);
            if (translated is ImapException { Kind: ImapErrorKind.AuthenticationFailed } refused)
            {
                lock (_stateGate)
                {
                    _authFailure = refused;
                }
            }

            if (ReferenceEquals(translated, error))
            {
                throw;
            }

            throw translated;
        }
    }

    private void ThrowIfRefused()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_stateGate)
        {
            if (_authFailure is { } failure)
            {
                throw new ImapException(failure.Kind, failure.Code, failure.ServerText);
            }
        }
    }

    private async Task<T> RunAsync<T>(Func<ImapClient, CancellationToken, Task<T>> work, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(ImapPriority.IsForeground, cancellationToken).ConfigureAwait(false);
        try
        {
            if (_command is not { IsConnected: true, IsAuthenticated: true })
            {
                _command?.Dispose();
                _command = null;
                _command = await OpenClientAsync(compress: true, cancellationToken).ConfigureAwait(false);
            }

            try
            {
                return await work(_command, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error)
            {
                var translated = ImapErrors.Translate(error);
                if (translated is ImapException { Kind: ImapErrorKind.AuthenticationFailed } refused)
                {
                    lock (_stateGate)
                    {
                        _authFailure = refused;
                    }
                }

                if (translated is ImapException { Kind: not ImapErrorKind.CommandFailed } || error is OperationCanceledException)
                {
                    // The connection is in an unknown state: the next call opens a new one.
                    _command?.Dispose();
                    _command = null;
                }

                if (ReferenceEquals(translated, error))
                {
                    throw;
                }

                throw translated;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private static async Task<IMailFolder> FolderAsync(ImapClient client, string mailbox, CancellationToken cancellationToken) =>
        string.Equals(mailbox, "INBOX", StringComparison.OrdinalIgnoreCase)
            ? client.Inbox
            : await client.GetFolderAsync(mailbox, cancellationToken).ConfigureAwait(false);

    /// <summary>The mailbox, opened read-write (a run of commands on one mailbox selects it once).</summary>
    private static async Task<IMailFolder> OpenAsync(ImapClient client, string mailbox, CancellationToken cancellationToken)
    {
        var folder = await FolderAsync(client, mailbox, cancellationToken).ConfigureAwait(false);
        if (!folder.IsOpen)
        {
            await folder.OpenAsync(FolderAccess.ReadWrite, cancellationToken).ConfigureAwait(false);
        }

        return folder;
    }

    // MARK: Listing and selecting

    public Task<IReadOnlyList<ImapListEntry>> ListMailboxesAsync(CancellationToken cancellationToken) =>
        RunAsync<IReadOnlyList<ImapListEntry>>(
            async (client, token) =>
            {
                var folders = await client.GetFoldersAsync(client.PersonalNamespaces[0], StatusItems.None, subscribedOnly: false, token).ConfigureAwait(false);
                var entries = new List<ImapListEntry>();
                void Collect(IMailFolder folder)
                {
                    entries.Add(new ImapListEntry(folder.FullName, AttributeNames(folder.Attributes)));
                }

                if (!folders.Any(folder => string.Equals(folder.FullName, "INBOX", StringComparison.OrdinalIgnoreCase)))
                {
                    Collect(client.Inbox);
                }

                foreach (var folder in folders)
                {
                    Collect(folder);
                }

                return entries;
            },
            cancellationToken);

    internal static IReadOnlyList<string> AttributeNames(FolderAttributes attributes)
    {
        var names = new List<string>();
        void Add(FolderAttributes flag, string name)
        {
            if ((attributes & flag) != 0)
            {
                names.Add(name);
            }
        }

        Add(FolderAttributes.NoSelect, "\\Noselect");
        Add(FolderAttributes.NonExistent, "\\NonExistent");
        Add(FolderAttributes.HasChildren, "\\HasChildren");
        Add(FolderAttributes.HasNoChildren, "\\HasNoChildren");
        Add(FolderAttributes.All, "\\All");
        Add(FolderAttributes.Archive, "\\Archive");
        Add(FolderAttributes.Drafts, "\\Drafts");
        Add(FolderAttributes.Flagged, "\\Flagged");
        Add(FolderAttributes.Important, "\\Important");
        Add(FolderAttributes.Junk, "\\Junk");
        Add(FolderAttributes.Sent, "\\Sent");
        Add(FolderAttributes.Trash, "\\Trash");
        return names;
    }

    public Task CreateMailboxAsync(string mailbox, CancellationToken cancellationToken) =>
        RunAsync<bool>(
            async (client, token) =>
            {
                var current = (IMailFolder)client.GetFolder(client.PersonalNamespaces[0]);
                var path = string.Empty;
                var parts = mailbox.Split('/');
                for (var index = 0; index < parts.Length; index++)
                {
                    path = path.Length == 0 ? parts[index] : path + "/" + parts[index];
                    if (index < parts.Length - 1)
                    {
                        try
                        {
                            current = await client.GetFolderAsync(path, token).ConfigureAwait(false);
                            continue;
                        }
                        catch (FolderNotFoundException)
                        {
                            // The parent does not exist yet: it is created below, like Gmail's own label editor does.
                        }
                    }

                    current = await current.CreateAsync(parts[index], isMessageFolder: true, token).ConfigureAwait(false)
                        ?? throw new ImapException(ImapErrorKind.ProtocolViolation);
                }

                return true;
            },
            cancellationToken);

    public Task RenameMailboxAsync(string mailbox, string newName, CancellationToken cancellationToken) =>
        RunAsync<bool>(
            async (client, token) =>
            {
                var folder = await FolderAsync(client, mailbox, token).ConfigureAwait(false);
                var cut = newName.LastIndexOf('/');
                var parent = cut < 0
                    ? (IMailFolder)client.GetFolder(client.PersonalNamespaces[0])
                    : await client.GetFolderAsync(newName[..cut], token).ConfigureAwait(false);
                await folder.RenameAsync(parent, cut < 0 ? newName : newName[(cut + 1)..], token).ConfigureAwait(false);
                return true;
            },
            cancellationToken);

    public Task DeleteMailboxAsync(string mailbox, CancellationToken cancellationToken) =>
        RunAsync<bool>(
            async (client, token) =>
            {
                var folder = await FolderAsync(client, mailbox, token).ConfigureAwait(false);
                await folder.DeleteAsync(token).ConfigureAwait(false);
                return true;
            },
            cancellationToken);

    public Task<ImapMailboxStatus> SelectAsync(string mailbox, CancellationToken cancellationToken) =>
        RunAsync(
            async (client, token) =>
            {
                var folder = await FolderAsync(client, mailbox, token).ConfigureAwait(false);
                if (folder.IsOpen)
                {
                    // Re-selecting is what refreshes UIDNEXT and HIGHESTMODSEQ.
                    await folder.CloseAsync(expunge: false, token).ConfigureAwait(false);
                }

                await folder.OpenAsync(FolderAccess.ReadWrite, token).ConfigureAwait(false);
                return new ImapMailboxStatus(
                    folder.Count,
                    folder.UidValidity == 0 ? null : folder.UidValidity,
                    folder.UidNext?.Id,
                    folder.HighestModSeq == 0 ? null : folder.HighestModSeq);
            },
            cancellationToken);

    public Task<ImapMailboxCounts> StatusAsync(string mailbox, CancellationToken cancellationToken) =>
        RunAsync(
            async (client, token) =>
            {
                // STATUS never changes the selected mailbox, so the folder that is open stays open.
                var folder = await FolderAsync(client, mailbox, token).ConfigureAwait(false);
                await folder.StatusAsync(StatusItems.Count | StatusItems.Unread, token).ConfigureAwait(false);
                return new ImapMailboxCounts(folder.Count, folder.Unread);
            },
            cancellationToken);

    // MARK: Fetching

    public Task<IReadOnlyList<ImapFetchData>> FetchHeadersAsync(
        string mailbox, IReadOnlyList<ImapUidRange> uidRanges, CancellationToken cancellationToken) =>
        RunAsync<IReadOnlyList<ImapFetchData>>(
            async (client, token) =>
            {
                var folder = await OpenAsync(client, mailbox, token).ConfigureAwait(false);
                var request = new FetchRequest(HeaderItems, HeaderFieldNames);
                var found = new List<ImapFetchData>();
                foreach (var set in UidSets(uidRanges))
                {
                    foreach (var summary in await folder.FetchAsync(set, request, token).ConfigureAwait(false))
                    {
                        found.Add(Map(summary));
                    }
                }

                return found;
            },
            cancellationToken);

    /// <summary>The closed ranges as one set (one FETCH), each open-ended range on its own.</summary>
    private static IEnumerable<IList<UniqueId>> UidSets(IReadOnlyList<ImapUidRange> ranges)
    {
        var closed = new UniqueIdSet(SortOrder.Ascending);
        foreach (var range in ranges.Where(range => !range.IsOpenEnded))
        {
            for (var uid = (long)range.First; uid <= range.Last; uid++)
            {
                closed.Add(new UniqueId((uint)uid));
            }
        }

        if (closed.Count > 0)
        {
            yield return closed;
        }

        foreach (var range in ranges.Where(range => range.IsOpenEnded))
        {
            yield return new UniqueIdRange(new UniqueId(range.First), UniqueId.MaxValue);
        }
    }

    public Task<IReadOnlyList<ImapFetchData>> FetchChangesAsync(string mailbox, ulong modSeq, CancellationToken cancellationToken) =>
        RunAsync<IReadOnlyList<ImapFetchData>>(
            async (client, token) =>
            {
                var folder = await OpenAsync(client, mailbox, token).ConfigureAwait(false);
                var request = new FetchRequest(MessageSummaryItems.UniqueId | MessageSummaryItems.Flags | MessageSummaryItems.GMailLabels)
                {
                    ChangedSince = modSeq,
                };
                return [.. (await folder.FetchAsync(UniqueIdRange.All, request, token).ConfigureAwait(false)).Select(Map)];
            },
            cancellationToken);

    public Task<IReadOnlyList<ImapFetchData>> FetchIdentitiesAsync(string mailbox, CancellationToken cancellationToken) =>
        RunAsync<IReadOnlyList<ImapFetchData>>(
            async (client, token) =>
            {
                var folder = await OpenAsync(client, mailbox, token).ConfigureAwait(false);
                if (folder.Count == 0)
                {
                    return [];
                }

                var request = new FetchRequest(
                    MessageSummaryItems.UniqueId | MessageSummaryItems.Flags | MessageSummaryItems.GMailMessageId | MessageSummaryItems.GMailThreadId);
                return [.. (await folder.FetchAsync(UniqueIdRange.All, request, token).ConfigureAwait(false)).Select(Map)];
            },
            cancellationToken);

    private static ImapFetchData Map(IMessageSummary summary) =>
        new()
        {
            Uid = summary.UniqueId.IsValid ? summary.UniqueId.Id : null,
            Flags = summary.Flags is { } flags ? FlagNames(flags) : null,
            Labels = summary.GMailLabels is { } labels ? [.. labels] : null,
            GmMsgId = summary.GMailMessageId,
            GmThreadId = summary.GMailThreadId,
            InternalDate = summary.InternalDate,
            Size = summary.Size is { } size ? (int)Math.Min(size, int.MaxValue) : null,
            HeaderFields = summary.Headers is { Count: > 0 } headers ? HeaderBytes(headers) : null,
            HasAttachments = summary.Body is { } body ? BodyStructureRules.HasAttachments(body) : null,
        };

    internal static IReadOnlyList<string> FlagNames(MessageFlags flags)
    {
        var names = new List<string>();
        if (flags.HasFlag(MessageFlags.Seen))
        {
            names.Add("\\Seen");
        }

        if (flags.HasFlag(MessageFlags.Answered))
        {
            names.Add("\\Answered");
        }

        if (flags.HasFlag(MessageFlags.Flagged))
        {
            names.Add("\\Flagged");
        }

        if (flags.HasFlag(MessageFlags.Deleted))
        {
            names.Add("\\Deleted");
        }

        if (flags.HasFlag(MessageFlags.Draft))
        {
            names.Add("\\Draft");
        }

        return names;
    }

    /// <summary>The header fields as the server sent them (raw field and value), ended by the blank line.</summary>
    internal static byte[] HeaderBytes(HeaderList headers)
    {
        using var stream = new MemoryStream();
        foreach (var header in headers)
        {
            stream.Write(header.RawField);
            stream.WriteByte((byte)':');
            stream.Write(header.RawValue);
            if (header.RawValue.Length == 0 || header.RawValue[^1] != (byte)'\n')
            {
                stream.WriteByte((byte)'\r');
                stream.WriteByte((byte)'\n');
            }
        }

        stream.WriteByte((byte)'\r');
        stream.WriteByte((byte)'\n');
        return stream.ToArray();
    }

    public Task<IReadOnlyList<uint>> GetUidsAsync(string mailbox, CancellationToken cancellationToken) =>
        RunAsync<IReadOnlyList<uint>>(
            async (client, token) =>
            {
                var folder = await OpenAsync(client, mailbox, token).ConfigureAwait(false);
                if (folder.Count == 0)
                {
                    return [];
                }

                return [.. (await folder.SearchAsync(SearchQuery.All, token).ConfigureAwait(false)).Select(uid => uid.Id).Order()];
            },
            cancellationToken);

    public Task<IReadOnlyDictionary<uint, byte[]>> FetchMessagesAsync(
        string mailbox, IReadOnlyList<uint> uids, int? prefix, CancellationToken cancellationToken) =>
        RunAsync<IReadOnlyDictionary<uint, byte[]>>(
            async (client, token) =>
            {
                var folder = await OpenAsync(client, mailbox, token).ConfigureAwait(false);
                var found = new Dictionary<uint, byte[]>();
                foreach (var chunk in uids.Distinct().Order().Chunk(8))
                {
                    var ids = chunk.Select(uid => new UniqueId(uid)).ToList();
                    if (prefix is { } length)
                    {
                        foreach (var id in ids)
                        {
                            try
                            {
                                using var stream = await folder.GetStreamAsync(id, 0, length, token).ConfigureAwait(false);
                                found[id.Id] = await ReadAllAsync(stream, token).ConfigureAwait(false);
                            }
                            catch (MessageNotFoundException)
                            {
                                // Gone from the server: missing from the answer.
                            }
                        }

                        continue;
                    }

                    try
                    {
                        await ((ImapFolder)folder).GetStreamsAsync(
                            ids,
                            async (_, _, id, stream, innerToken) => found[id.Id] = await ReadAllAsync(stream, innerToken).ConfigureAwait(false),
                            token).ConfigureAwait(false);
                    }
                    catch (MessageNotFoundException)
                    {
                        // Some of them are gone from the server: the others were delivered already.
                    }
                }

                return found;
            },
            cancellationToken);

    private static async Task<byte[]> ReadAllAsync(Stream stream, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
        return buffer.ToArray();
    }

    // MARK: Changing

    public Task UpdateFlagsAsync(
        string mailbox, IReadOnlyList<uint> uids, ImapStoreMode mode, IReadOnlyList<string> flags, CancellationToken cancellationToken)
    {
        if (uids.Count == 0)
        {
            return Task.CompletedTask;
        }

        return RunAsync(
            async (client, token) =>
            {
                var folder = await OpenAsync(client, mailbox, token).ConfigureAwait(false);
                var request = new StoreFlagsRequest(mode == ImapStoreMode.Add ? StoreAction.Add : StoreAction.Remove, FlagsOf(flags)) { Silent = true };
                await folder.StoreAsync(Ids(uids), request, token).ConfigureAwait(false);
                return 0;
            },
            cancellationToken);
    }

    private static MessageFlags FlagsOf(IEnumerable<string> names)
    {
        var flags = MessageFlags.None;
        foreach (var name in names)
        {
            flags |= name.ToUpperInvariant() switch
            {
                "\\SEEN" => MessageFlags.Seen,
                "\\ANSWERED" => MessageFlags.Answered,
                "\\FLAGGED" => MessageFlags.Flagged,
                "\\DELETED" => MessageFlags.Deleted,
                "\\DRAFT" => MessageFlags.Draft,
                _ => MessageFlags.None,
            };
        }

        return flags;
    }

    public Task UpdateLabelsAsync(
        string mailbox, IReadOnlyList<uint> uids, ImapStoreMode mode, IReadOnlyList<string> labels, CancellationToken cancellationToken)
    {
        if (uids.Count == 0)
        {
            return Task.CompletedTask;
        }

        return RunAsync(
            async (client, token) =>
            {
                var folder = await OpenAsync(client, mailbox, token).ConfigureAwait(false);
                var request = new StoreLabelsRequest(mode == ImapStoreMode.Add ? StoreAction.Add : StoreAction.Remove, labels) { Silent = true };
                await folder.StoreAsync(Ids(uids), request, token).ConfigureAwait(false);
                return 0;
            },
            cancellationToken);
    }

    private static List<UniqueId> Ids(IEnumerable<uint> uids) => [.. uids.Distinct().Order().Select(uid => new UniqueId(uid))];

    public Task<ImapMoveResult> MoveAsync(string mailbox, IReadOnlyList<uint> uids, string destination, CancellationToken cancellationToken) =>
        RunAsync(
            async (client, token) =>
            {
                var folder = await OpenAsync(client, mailbox, token).ConfigureAwait(false);
                var target = await FolderAsync(client, destination, token).ConfigureAwait(false);
                var map = await folder.MoveToAsync(Ids(uids), new MoveRequest(target), token).ConfigureAwait(false);
                return new ImapMoveResult(map is null ? [] : [.. map.Destination.Select(uid => uid.Id)]);
            },
            cancellationToken);

    public Task<ImapAppendResult> AppendAsync(
        string mailbox, byte[] message, IReadOnlyList<string> flags, DateTimeOffset? internalDate, CancellationToken cancellationToken) =>
        RunAsync(
            async (client, token) =>
            {
                var folder = await FolderAsync(client, mailbox, token).ConfigureAwait(false);
                using var stream = new MemoryStream(message, writable: false);
                var parsed = await MimeMessage.LoadAsync(stream, token).ConfigureAwait(false);
                var request = internalDate is { } when
                    ? new AppendRequest(parsed, FlagsOf(flags), when)
                    : new AppendRequest(parsed, FlagsOf(flags));
                var uid = await folder.AppendAsync(request, token).ConfigureAwait(false);
                return new ImapAppendResult(uid?.Id);
            },
            cancellationToken);

    public Task DeleteMessagesAsync(string mailbox, IReadOnlyList<uint> uids, CancellationToken cancellationToken)
    {
        if (uids.Count == 0)
        {
            return Task.CompletedTask;
        }

        return RunAsync(
            async (client, token) =>
            {
                var folder = await OpenAsync(client, mailbox, token).ConfigureAwait(false);
                var ids = Ids(uids);
                await folder.StoreAsync(ids, new StoreFlagsRequest(StoreAction.Add, MessageFlags.Deleted) { Silent = true }, token).ConfigureAwait(false);
                await folder.ExpungeAsync(ids, token).ConfigureAwait(false);
                return 0;
            },
            cancellationToken);
    }

    // MARK: Searching

    public Task<IReadOnlyList<uint>> SearchRawAsync(string mailbox, string query, CancellationToken cancellationToken) =>
        RunAsync<IReadOnlyList<uint>>(
            async (client, token) =>
            {
                var folder = await OpenAsync(client, mailbox, token).ConfigureAwait(false);
                return [.. (await folder.SearchAsync(SearchQuery.GMailRawSearch(query), token).ConfigureAwait(false)).Select(uid => uid.Id).Order()];
            },
            cancellationToken);

    public Task<IReadOnlyList<uint>> SearchMessageIdAsync(string mailbox, ulong gmMessageId, CancellationToken cancellationToken) =>
        RunAsync<IReadOnlyList<uint>>(
            async (client, token) =>
            {
                var folder = await OpenAsync(client, mailbox, token).ConfigureAwait(false);
                return [.. (await folder.SearchAsync(SearchQuery.GMailMessageId(gmMessageId), token).ConfigureAwait(false)).Select(uid => uid.Id).Order()];
            },
            cancellationToken);

    // MARK: IDLE

    public async Task IdleAsync(string mailbox, Action<ImapEvent> onEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(onEvent);
        using var client = await OpenClientAsync(compress: false, cancellationToken).ConfigureAwait(false);
        try
        {
            var folder = await FolderAsync(client, mailbox, cancellationToken).ConfigureAwait(false);
            await folder.OpenAsync(FolderAccess.ReadOnly, cancellationToken).ConfigureAwait(false);
            folder.CountChanged += (_, _) => onEvent(new ImapEvent(ImapEventKind.Exists));
            folder.MessageExpunged += (_, _) => onEvent(new ImapEvent(ImapEventKind.Expunge));
            folder.MessageFlagsChanged += (_, _) => onEvent(new ImapEvent(ImapEventKind.Fetch));
            while (!cancellationToken.IsCancellationRequested)
            {
                using var done = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                done.CancelAfter(IdleRestart);
                await client.IdleAsync(done.Token, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            var translated = ImapErrors.Translate(error);
            if (translated is ImapException { Kind: ImapErrorKind.AuthenticationFailed } refused)
            {
                lock (_stateGate)
                {
                    _authFailure = refused;
                }
            }

            if (ReferenceEquals(translated, error))
            {
                throw;
            }

            throw translated;
        }
    }

    // MARK: Closing

    public async Task CloseAsync()
    {
        await _gate.WaitAsync(foreground: false, CancellationToken.None).ConfigureAwait(false);
        try
        {
            var client = _command;
            _command = null;
            if (client is not null)
            {
                try
                {
                    if (client.IsConnected)
                    {
                        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                        await client.DisconnectAsync(quit: true, limit.Token).ConfigureAwait(false);
                    }
                }
#pragma warning disable CA1031 // Closing is best effort: a dead connection is simply dropped.
                catch (Exception)
#pragma warning restore CA1031
                {
                    // Dropped.
                }

                client.Dispose();
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        await CloseAsync().ConfigureAwait(false);
        _disposed = true;
    }

    internal static string Describe(ulong id) => id.ToString("x", CultureInfo.InvariantCulture);
}
