using System.Globalization;
using System.Text;
using GNative.Core.Imap;

namespace GNative.Core.Tests.Sync;

/// <summary>
/// An in-memory Gmail behind <see cref="IGmailServer"/>: messages with Gmail ids, flags and labels, the mailboxes Gmail derives from them
/// (All Mail, Inbox, Drafts, Sent, Trash, Spam), per-mailbox UIDs, a mod-sequence, IDLE and injectable failures. Ported from FakeGmail.swift.
/// Every message is fictitious.
/// </summary>
internal sealed class FakeGmailServer : IGmailServer
{
    public const string AllMail = "[Gmail]/All Mail";
    public const string Drafts = "[Gmail]/Drafts";
    public const string Sent = "[Gmail]/Sent Mail";
    public const string Trash = "[Gmail]/Trash";
    public const string Spam = "[Gmail]/Spam";
    public const string Inbox = "INBOX";

    private readonly object _gate = new();
    private readonly List<Entry> _messages = [];
    private readonly Dictionary<string, Dictionary<ulong, uint>> _uids = [];
    private readonly Dictionary<string, uint> _nextUid = [];
    private readonly List<(string Mailbox, Action<ImapEvent> Handler)> _idlers = [];
    private readonly List<string> _calls = [];
    private readonly List<string> _userMailboxes = [];
    private ulong _next = 1000;
    private ulong _modSeq = 1;

    public FakeGmailServer(string email) => Email = email;

    public string Email { get; }

    /// <summary>Runs at the start of every call with its name; a returned exception is thrown.</summary>
    public Func<string, Exception?>? Fault { get; set; }

    /// <summary>When set, the server answers without these capabilities of CONDSTORE: HIGHESTMODSEQ comes back as null.</summary>
    public bool NoModSeq { get; set; }

    private sealed class Entry
    {
        public required ulong MsgId { get; init; }

        public required ulong ThreadId { get; init; }

        public required byte[] Raw { get; set; }

        public required DateTimeOffset Date { get; init; }

        public HashSet<string> Flags { get; } = new(StringComparer.OrdinalIgnoreCase);

        public HashSet<string> Labels { get; } = new(StringComparer.OrdinalIgnoreCase);

        public bool HasAttachment { get; init; }

        public bool InTrash { get; set; }

        public bool InSpam { get; set; }

        public ulong ModSeq { get; set; }
    }

    // MARK: Test surface

    public IReadOnlyList<string> Calls
    {
        get
        {
            lock (_gate)
            {
                return [.. _calls];
            }
        }
    }

    private readonly List<int> _headerRanges = [];
    private readonly List<uint[]> _bodyFetches = [];

    /// <summary>The number of UID ranges of each FETCH-HEADERS call, in order.</summary>
    public IReadOnlyList<int> HeaderRangeCounts
    {
        get
        {
            lock (_gate)
            {
                return [.. _headerRanges];
            }
        }
    }

    /// <summary>The UIDs of each full-body FETCH call, in order (prefix fetches are not counted).</summary>
    public IReadOnlyList<uint[]> BodyFetches
    {
        get
        {
            lock (_gate)
            {
                return [.. _bodyFetches];
            }
        }
    }

    /// <summary>When set, a full-body FETCH answers only after this long (a slow server behind the backfill).</summary>
    public TimeSpan? BodyDelay { get; set; }

    public int CallCount(string prefix) => Calls.Count(call => call.StartsWith(prefix, StringComparison.Ordinal));

    public static string Hex(ulong id) => id.ToString("x", CultureInfo.InvariantCulture);

    /// <summary>A fictitious message. Returns its message id (decimal); the store's id is <see cref="Hex"/> of it.</summary>
    public ulong Add(
        string subject,
        ulong? thread = null,
        double ageSeconds = 0,
        bool inbox = true,
        bool read = false,
        bool starred = false,
        string from = "carol@example.test",
        string body = "Hello from a fictitious sender.",
        string[]? labels = null,
        string? messageId = null,
        bool attachment = false)
    {
        lock (_gate)
        {
            var id = _next++;
            var entry = new Entry
            {
                MsgId = id,
                ThreadId = thread ?? id,
                Raw = Mime(subject, from, Email, messageId ?? $"{id}@example.test", body),
                Date = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000).AddSeconds(-ageSeconds),
                ModSeq = ++_modSeq,
                HasAttachment = attachment,
            };
            if (inbox)
            {
                _ = entry.Labels.Add("\\Inbox");
            }

            foreach (var label in labels ?? [])
            {
                _ = entry.Labels.Add(label);
            }

            if (read)
            {
                _ = entry.Flags.Add("\\Seen");
            }

            if (starred)
            {
                _ = entry.Flags.Add("\\Flagged");
            }

            _messages.Add(entry);
            return id;
        }
    }

    /// <summary>New mail arrives and IDLE reports it.</summary>
    public ulong Receive(string subject, string body = "Your code is 482913.", string from = "carol@example.test")
    {
        var id = Add(subject, body: body, from: from);
        RaiseExists(Inbox);
        return id;
    }

    public void RaiseExists(string mailbox)
    {
        List<Action<ImapEvent>> targets;
        lock (_gate)
        {
            targets = [.. _idlers.Where(idler => idler.Mailbox == mailbox).Select(idler => idler.Handler)];
        }

        foreach (var handler in targets)
        {
            handler(new ImapEvent(ImapEventKind.Exists));
        }
    }

    public int IdlerCount
    {
        get
        {
            lock (_gate)
            {
                return _idlers.Count;
            }
        }
    }

    public void SetFlag(ulong id, string flag, bool on)
    {
        lock (_gate)
        {
            var entry = Find(id);
            _ = on ? entry.Flags.Add(flag) : entry.Flags.Remove(flag);
            entry.ModSeq = ++_modSeq;
        }
    }

    public void SetLabel(ulong id, string label, bool on)
    {
        lock (_gate)
        {
            var entry = Find(id);
            _ = on ? entry.Labels.Add(label) : entry.Labels.Remove(label);
            entry.ModSeq = ++_modSeq;
        }
    }

    public void MoveToTrash(ulong id)
    {
        lock (_gate)
        {
            var entry = Find(id);
            entry.InTrash = true;
            _ = entry.Labels.Remove("\\Inbox");
            entry.ModSeq = ++_modSeq;
        }
    }

    public void Expunge(ulong id)
    {
        lock (_gate)
        {
            _ = _messages.RemoveAll(entry => entry.MsgId == id);
        }
    }

    public IReadOnlyCollection<string> FlagsOf(ulong id)
    {
        lock (_gate)
        {
            return [.. Find(id).Flags];
        }
    }

    public IReadOnlyCollection<string> LabelsOf(ulong id)
    {
        lock (_gate)
        {
            return [.. Find(id).Labels];
        }
    }

    public bool IsTrashed(ulong id)
    {
        lock (_gate)
        {
            return Find(id).InTrash;
        }
    }

    public bool Exists(ulong id)
    {
        lock (_gate)
        {
            return _messages.Any(entry => entry.MsgId == id);
        }
    }

    /// <summary>The ids of the messages in a mailbox, in UID order.</summary>
    public IReadOnlyList<ulong> IdsIn(string mailbox)
    {
        lock (_gate)
        {
            return [.. Refresh(mailbox).Select(entry => entry.MsgId)];
        }
    }

    public byte[] RawOf(ulong id)
    {
        lock (_gate)
        {
            return Find(id).Raw;
        }
    }

    /// <summary>The server-side copy Gmail keeps in Sent Mail of a message submitted over SMTP.</summary>
    public ulong SaveSentCopy(byte[] raw)
    {
        lock (_gate)
        {
            var id = _next++;
            var entry = new Entry { MsgId = id, ThreadId = id, Raw = raw, Date = DateTimeOffset.FromUnixTimeSeconds(1_700_000_000), ModSeq = ++_modSeq };
            _ = entry.Labels.Add("\\Sent");
            _ = entry.Flags.Add("\\Seen");
            _messages.Add(entry);
            return id;
        }
    }

    public static byte[] Mime(string subject, string from, string to, string messageId, string body) =>
        Encoding.UTF8.GetBytes(
            $"From: {from}\r\nTo: {to}\r\nSubject: {subject}\r\nDate: Tue, 14 Nov 2023 22:13:20 +0000\r\nMessage-ID: <{messageId}>\r\n"
            + $"MIME-Version: 1.0\r\nContent-Type: text/plain; charset=utf-8\r\n\r\n{body}\r\n");

    // MARK: Model

    private Entry Find(ulong id) => _messages.First(entry => entry.MsgId == id);

    private static bool IsMember(Entry entry, string mailbox) => mailbox switch
    {
        AllMail => !entry.InTrash && !entry.InSpam,
        Inbox => entry.Labels.Contains("\\Inbox") && !entry.InTrash && !entry.InSpam,
        Drafts => entry.Flags.Contains("\\Draft") && !entry.InTrash && !entry.InSpam,
        Sent => entry.Labels.Contains("\\Sent") && !entry.InTrash && !entry.InSpam,
        Trash => entry.InTrash,
        Spam => entry.InSpam,
        _ => entry.Labels.Contains(mailbox) && !entry.InTrash && !entry.InSpam,
    };

    /// <summary>Gives new members a UID in arrival order and forgets the ones that left.</summary>
    private List<Entry> Refresh(string mailbox)
    {
        if (!_uids.TryGetValue(mailbox, out var map))
        {
            map = [];
            _uids[mailbox] = map;
            _nextUid[mailbox] = 1;
        }

        var members = _messages.Where(entry => IsMember(entry, mailbox)).ToList();
        var ids = members.Select(entry => entry.MsgId).ToHashSet();
        foreach (var gone in map.Keys.Where(id => !ids.Contains(id)).ToList())
        {
            _ = map.Remove(gone);
        }

        foreach (var entry in members.Where(entry => !map.ContainsKey(entry.MsgId)))
        {
            map[entry.MsgId] = _nextUid[mailbox]++;
        }

        return [.. members.OrderBy(entry => map[entry.MsgId])];
    }

    private uint UidOf(string mailbox, Entry entry) => _uids[mailbox][entry.MsgId];

    private Entry? ByUid(string mailbox, uint uid) => Refresh(mailbox).FirstOrDefault(entry => UidOf(mailbox, entry) == uid);

    private void Enter(string call)
    {
        lock (_gate)
        {
            _calls.Add(call);
        }

        if (Fault?.Invoke(call) is { } fault)
        {
            throw fault;
        }
    }

    private static IReadOnlyList<string> SystemFlags(Entry entry) => [.. entry.Flags];

    private static byte[] HeaderBytes(byte[] raw)
    {
        var text = Encoding.UTF8.GetString(raw);
        var end = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        return Encoding.UTF8.GetBytes(end < 0 ? text : text[..(end + 4)]);
    }

    private ImapFetchData Data(string mailbox, Entry entry, bool headers) => new()
    {
        Uid = UidOf(mailbox, entry),
        Flags = SystemFlags(entry),
        Labels = [.. entry.Labels],
        GmMsgId = entry.MsgId,
        GmThreadId = entry.ThreadId,
        InternalDate = entry.Date,
        Size = entry.Raw.Length,
        HeaderFields = headers ? HeaderBytes(entry.Raw) : null,
        HasAttachments = headers ? entry.HasAttachment : null,
    };

    // MARK: IGmailServer

    public Task<IReadOnlyList<ImapListEntry>> ListMailboxesAsync(CancellationToken cancellationToken)
    {
        Enter("LIST");
        lock (_gate)
        {
            List<ImapListEntry> entries =
            [
                new(Inbox, []),
                new("[Gmail]", ["\\Noselect"]),
                new(AllMail, ["\\All"]),
                new(Drafts, ["\\Drafts"]),
                new(Sent, ["\\Sent"]),
                new(Trash, ["\\Trash"]),
                new(Spam, ["\\Junk"]),
                new("[Gmail]/Starred", ["\\Flagged"]),
                new("[Gmail]/Important", ["\\Important"]),
                .. _userMailboxes.Select(name => new ImapListEntry(name, [])),
            ];
            return Task.FromResult<IReadOnlyList<ImapListEntry>>(entries);
        }
    }

    public Task CreateMailboxAsync(string mailbox, CancellationToken cancellationToken)
    {
        Enter("CREATE " + mailbox);
        lock (_gate)
        {
            if (_userMailboxes.Contains(mailbox, StringComparer.OrdinalIgnoreCase))
            {
                throw new ImapException(ImapErrorKind.CommandFailed, ImapFailureCode.AlreadyExists);
            }

            _userMailboxes.Add(mailbox);
        }

        return Task.CompletedTask;
    }

    public Task RenameMailboxAsync(string mailbox, string newName, CancellationToken cancellationToken)
    {
        Enter("RENAME " + mailbox);
        lock (_gate)
        {
            if (!_userMailboxes.Remove(mailbox))
            {
                throw new ImapException(ImapErrorKind.CommandFailed, ImapFailureCode.NonExistent);
            }

            _userMailboxes.Add(newName);
            foreach (var entry in _messages.Where(entry => entry.Labels.Remove(mailbox)))
            {
                _ = entry.Labels.Add(newName);
                entry.ModSeq = ++_modSeq;
            }
        }

        return Task.CompletedTask;
    }

    public Task DeleteMailboxAsync(string mailbox, CancellationToken cancellationToken)
    {
        Enter("DELETE " + mailbox);
        lock (_gate)
        {
            _ = _userMailboxes.Remove(mailbox);
            foreach (var entry in _messages.Where(entry => entry.Labels.Remove(mailbox)))
            {
                entry.ModSeq = ++_modSeq;
            }
        }

        return Task.CompletedTask;
    }

    public Task<ImapMailboxStatus> SelectAsync(string mailbox, CancellationToken cancellationToken)
    {
        Enter("SELECT " + mailbox);
        lock (_gate)
        {
            var members = Refresh(mailbox);
            return Task.FromResult(new ImapMailboxStatus(members.Count, 1, _nextUid[mailbox], NoModSeq ? null : _modSeq));
        }
    }

    public Task<ImapMailboxCounts> StatusAsync(string mailbox, CancellationToken cancellationToken)
    {
        Enter("STATUS " + mailbox);
        lock (_gate)
        {
            var members = Refresh(mailbox);
            return Task.FromResult(new ImapMailboxCounts(members.Count, members.Count(entry => !entry.Flags.Contains("\\Seen"))));
        }
    }

    public Task<IReadOnlyList<ImapFetchData>> FetchHeadersAsync(string mailbox, IReadOnlyList<ImapUidRange> uidRanges, CancellationToken cancellationToken)
    {
        Enter("FETCH-HEADERS " + mailbox);
        lock (_gate)
        {
            _headerRanges.Add(uidRanges.Count);
            var members = Refresh(mailbox);
            var top = members.Count == 0 ? 0 : members.Max(entry => UidOf(mailbox, entry));
            bool Wanted(uint uid) => uidRanges.Any(range => uid >= range.First && uid <= (range.Last == uint.MaxValue ? top : range.Last));
            IReadOnlyList<ImapFetchData> result = [.. members.Where(entry => Wanted(UidOf(mailbox, entry))).Select(entry => Data(mailbox, entry, headers: true))];
            return Task.FromResult(result);
        }
    }

    public Task<IReadOnlyList<ImapFetchData>> FetchChangesAsync(string mailbox, ulong modSeq, CancellationToken cancellationToken)
    {
        Enter("FETCH-CHANGES " + mailbox);
        lock (_gate)
        {
            IReadOnlyList<ImapFetchData> result = [.. Refresh(mailbox).Where(entry => entry.ModSeq > modSeq).Select(entry => Data(mailbox, entry, headers: false))];
            return Task.FromResult(result);
        }
    }

    public Task<IReadOnlyList<ImapFetchData>> FetchIdentitiesAsync(string mailbox, CancellationToken cancellationToken)
    {
        Enter("FETCH-IDENTITIES " + mailbox);
        lock (_gate)
        {
            IReadOnlyList<ImapFetchData> result = [.. Refresh(mailbox).Select(entry => Data(mailbox, entry, headers: false))];
            return Task.FromResult(result);
        }
    }

    public Task<IReadOnlyList<uint>> GetUidsAsync(string mailbox, CancellationToken cancellationToken)
    {
        Enter("UIDS " + mailbox);
        lock (_gate)
        {
            IReadOnlyList<uint> result = [.. Refresh(mailbox).Select(entry => UidOf(mailbox, entry))];
            return Task.FromResult(result);
        }
    }

    public Task<IReadOnlyDictionary<uint, byte[]>> FetchMessagesAsync(string mailbox, IReadOnlyList<uint> uids, int? prefix, CancellationToken cancellationToken)
    {
        Enter("FETCH-BODIES " + mailbox);
        lock (_gate)
        {
            if (prefix is null)
            {
                _bodyFetches.Add([.. uids]);
            }

            var result = new Dictionary<uint, byte[]>();
            foreach (var uid in uids)
            {
                if (ByUid(mailbox, uid) is { } entry)
                {
                    result[uid] = prefix is { } limit && limit < entry.Raw.Length ? entry.Raw[..limit] : entry.Raw;
                }
            }

            return BodyDelay is { } delay && prefix is null
                ? AfterAsync(delay, result, cancellationToken)
                : Task.FromResult<IReadOnlyDictionary<uint, byte[]>>(result);
        }
    }

    private static async Task<IReadOnlyDictionary<uint, byte[]>> AfterAsync(TimeSpan delay, Dictionary<uint, byte[]> result, CancellationToken cancellationToken)
    {
        await Task.Delay(delay, cancellationToken);
        return result;
    }

    public Task UpdateFlagsAsync(string mailbox, IReadOnlyList<uint> uids, ImapStoreMode mode, IReadOnlyList<string> flags, CancellationToken cancellationToken)
    {
        Enter("STORE-FLAGS " + mailbox);
        lock (_gate)
        {
            foreach (var uid in uids)
            {
                if (ByUid(mailbox, uid) is not { } entry)
                {
                    continue;
                }

                foreach (var flag in flags)
                {
                    _ = mode == ImapStoreMode.Add ? entry.Flags.Add(flag) : entry.Flags.Remove(flag);
                }

                entry.ModSeq = ++_modSeq;
            }
        }

        return Task.CompletedTask;
    }

    public Task UpdateLabelsAsync(string mailbox, IReadOnlyList<uint> uids, ImapStoreMode mode, IReadOnlyList<string> labels, CancellationToken cancellationToken)
    {
        Enter("STORE-LABELS " + mailbox);
        lock (_gate)
        {
            foreach (var uid in uids)
            {
                if (ByUid(mailbox, uid) is not { } entry)
                {
                    continue;
                }

                foreach (var label in labels)
                {
                    _ = mode == ImapStoreMode.Add ? entry.Labels.Add(label) : entry.Labels.Remove(label);
                }

                entry.ModSeq = ++_modSeq;
            }
        }

        return Task.CompletedTask;
    }

    public Task<ImapMoveResult> MoveAsync(string mailbox, IReadOnlyList<uint> uids, string destination, CancellationToken cancellationToken)
    {
        Enter("MOVE " + mailbox + " -> " + destination);
        lock (_gate)
        {
            var moved = uids.Select(uid => ByUid(mailbox, uid)).OfType<Entry>().ToList();
            foreach (var entry in moved)
            {
                entry.InTrash = destination == Trash;
                entry.InSpam = destination == Spam;
                if (entry.InTrash || entry.InSpam)
                {
                    _ = entry.Labels.Remove("\\Inbox");
                }

                if (destination == Inbox)
                {
                    _ = entry.Labels.Add("\\Inbox");
                }

                entry.ModSeq = ++_modSeq;
            }

            var members = Refresh(destination);
            _ = members;
            IReadOnlyList<uint> result = [.. moved.Where(entry => _uids[destination].ContainsKey(entry.MsgId)).Select(entry => _uids[destination][entry.MsgId])];
            return Task.FromResult(new ImapMoveResult(result));
        }
    }

    public Task<ImapAppendResult> AppendAsync(string mailbox, byte[] message, IReadOnlyList<string> flags, DateTimeOffset? internalDate, CancellationToken cancellationToken)
    {
        Enter("APPEND " + mailbox);
        lock (_gate)
        {
            var id = _next++;
            var entry = new Entry { MsgId = id, ThreadId = id, Raw = message, Date = internalDate ?? DateTimeOffset.FromUnixTimeSeconds(1_700_000_000), ModSeq = ++_modSeq };
            foreach (var flag in flags)
            {
                _ = entry.Flags.Add(flag);
            }

            if (mailbox == Drafts)
            {
                _ = entry.Flags.Add("\\Draft");
            }

            if (mailbox == Sent)
            {
                _ = entry.Labels.Add("\\Sent");
            }

            if (mailbox == Inbox)
            {
                _ = entry.Labels.Add("\\Inbox");
            }

            _messages.Add(entry);
            _ = Refresh(mailbox);
            return Task.FromResult(new ImapAppendResult(_uids[mailbox].TryGetValue(id, out var uid) ? uid : null));
        }
    }

    public Task DeleteMessagesAsync(string mailbox, IReadOnlyList<uint> uids, CancellationToken cancellationToken)
    {
        Enter("DELETE-MESSAGES " + mailbox);
        lock (_gate)
        {
            foreach (var uid in uids)
            {
                if (ByUid(mailbox, uid) is { } entry)
                {
                    _ = _messages.Remove(entry);
                }
            }
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<uint>> SearchRawAsync(string mailbox, string query, CancellationToken cancellationToken)
    {
        Enter("SEARCH " + mailbox + " " + query);
        lock (_gate)
        {
            var members = Refresh(mailbox);
            IEnumerable<Entry> hits;
            if (query.Equals("in:inbox", StringComparison.OrdinalIgnoreCase))
            {
                hits = members.Where(entry => entry.Labels.Contains("\\Inbox"));
            }
            else if (query.StartsWith("rfc822msgid:", StringComparison.OrdinalIgnoreCase))
            {
                var wanted = query["rfc822msgid:".Length..].Trim('<', '>');
                hits = members.Where(entry => Encoding.UTF8.GetString(entry.Raw).Contains("Message-ID: <" + wanted + ">", StringComparison.OrdinalIgnoreCase));
            }
            else
            {
                hits = members.Where(entry => Encoding.UTF8.GetString(entry.Raw).Contains(query, StringComparison.OrdinalIgnoreCase));
            }

            IReadOnlyList<uint> result = [.. hits.Select(entry => UidOf(mailbox, entry))];
            return Task.FromResult(result);
        }
    }

    public Task<IReadOnlyList<uint>> SearchMessageIdAsync(string mailbox, ulong gmMessageId, CancellationToken cancellationToken)
    {
        Enter("SEARCH-MSGID " + mailbox);
        lock (_gate)
        {
            IReadOnlyList<uint> result = [.. Refresh(mailbox).Where(entry => entry.MsgId == gmMessageId).Select(entry => UidOf(mailbox, entry))];
            return Task.FromResult(result);
        }
    }

    public async Task IdleAsync(string mailbox, Action<ImapEvent> onEvent, CancellationToken cancellationToken)
    {
        Enter("IDLE " + mailbox);
        var registration = (mailbox, onEvent);
        lock (_gate)
        {
            _idlers.Add(registration);
        }

        try
        {
            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // IDLE ends when the caller cancels it.
        }
        finally
        {
            lock (_gate)
            {
                _ = _idlers.Remove(registration);
            }
        }
    }

    public Task CloseAsync()
    {
        lock (_gate)
        {
            _calls.Add("CLOSE");
        }

        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>A submission server that records what it was given and can fail.</summary>
internal sealed class FakeSubmitter : GNative.Core.Imap.IMailSubmitting
{
    private readonly object _gate = new();
    private readonly List<(string Sender, IReadOnlyList<string> Recipients, byte[] Data)> _sent = [];

    public Action<byte[]>? OnSent { get; set; }

    public Exception? Failure { get; set; }

    public IReadOnlyList<(string Sender, IReadOnlyList<string> Recipients, byte[] Data)> Sent
    {
        get
        {
            lock (_gate)
            {
                return [.. _sent];
            }
        }
    }

    public Task SendAsync(string sender, IReadOnlyList<string> recipients, byte[] data, CancellationToken cancellationToken)
    {
        if (Failure is { } failure)
        {
            throw failure;
        }

        lock (_gate)
        {
            _sent.Add((sender, recipients, data));
        }

        OnSent?.Invoke(data);
        return Task.CompletedTask;
    }
}
