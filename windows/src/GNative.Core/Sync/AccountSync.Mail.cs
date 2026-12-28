using System.Globalization;
using GNative.Core.Imap;
using GNative.Core.Mime;
using GNative.Core.Model;
using GNative.Core.Store;
using ModelAttachment = GNative.Core.Model.Attachment;

namespace GNative.Core.Sync;

public sealed partial class AccountSync : Search.IRemoteMessageSearching
{
    private int _foregroundBusy;
    private readonly HashSet<string> _openingMailboxes = [];

    /// <summary>Foreground work in progress (a page load, a conversation being opened): the prefetch waits for it.</summary>
    internal int ForegroundBusy
    {
        get
        {
            lock (_gate)
            {
                return _foregroundBusy;
            }
        }
    }

    /// <summary>Mailboxes whose first page is being fetched for the user right now.</summary>
    internal IReadOnlyCollection<string> OpeningMailboxes
    {
        get
        {
            lock (_gate)
            {
                return [.. _openingMailboxes];
            }
        }
    }

    // MARK: Entry point

    internal async Task SyncMailAsync(CancellationToken cancellationToken)
    {
        if (await Store.GetAccountAsync(AccountId, cancellationToken).ConfigureAwait(false) is null)
        {
            throw SyncException.AccountNotFound();
        }

        await RefreshLabelsAsync(cancellationToken).ConfigureAwait(false);
        if (await Store.GetMailboxSyncStateAsync(AccountId, Names.AllMail, cancellationToken).ConfigureAwait(false) is { } state)
        {
            await IncrementalSyncAsync(state, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await InitialSyncAsync(cancellationToken).ConfigureAwait(false);
        }

        StartBackfill();
    }

    // MARK: Labels

    private static readonly string[] SpecialUse = ["\\All", "\\Drafts", "\\Sent", "\\Trash", "\\Junk", "\\Flagged", "\\Important"];

    /// <summary>LIST (SPECIAL-USE): the special mailboxes' names and the account's labels. Written only when it differs from the store.</summary>
    internal async Task RefreshLabelsAsync(CancellationToken cancellationToken)
    {
        var entries = await Server.ListMailboxesAsync(cancellationToken).ConfigureAwait(false);
        lock (_gate)
        {
            _names = MailboxNames.From(entries);
        }

        var labels = LabelMapping.SystemLabels.Select(entry => new Label(entry.Id, AccountId, entry.Name, LabelKind.System)).ToList();
        foreach (var entry in entries)
        {
            if (entry.Has("\\Noselect") || entry.Has("\\NonExistent") || entry.Name == "INBOX" || entry.Name.StartsWith("[Gmail]", StringComparison.Ordinal)
                || SpecialUse.Any(entry.Has))
            {
                continue;
            }

            labels.Add(new Label(entry.Name, AccountId, entry.Name, LabelKind.User));
        }

        var local = await Store.GetLabelsAsync(AccountId, cancellationToken).ConfigureAwait(false);
        if (new HashSet<Label>(labels).SetEquals(local))
        {
            return;
        }

        await Store.ReplaceLabelsAsync(AccountId, labels, cancellationToken).ConfigureAwait(false);
        Emit(new SyncEventKind.LabelsChanged());
    }

    /// <summary>Creates a label on Gmail (IMAP CREATE) and in the sidebar. Online only: Gmail is asked first. Returns the label's id (its full name).</summary>
    public async Task<string> CreateLabelAsync(string fullName, CancellationToken cancellationToken)
    {
        await Server.CreateMailboxAsync(fullName, cancellationToken).ConfigureAwait(false);
        await RefreshLabelsAsync(cancellationToken).ConfigureAwait(false);
        return fullName;
    }

    /// <summary>Renames a label (IMAP RENAME); the labels nested under it follow on Gmail and in the store.</summary>
    public async Task RenameLabelAsync(string id, string newFullName, CancellationToken cancellationToken)
    {
        await Server.RenameMailboxAsync(id, newFullName, cancellationToken).ConfigureAwait(false);
        await RefreshLabelsAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Deletes a label (IMAP DELETE). The messages stay; they only lose the label.</summary>
    public async Task DeleteLabelAsync(string id, CancellationToken cancellationToken)
    {
        await Server.DeleteMailboxAsync(id, cancellationToken).ConfigureAwait(false);
        await RefreshLabelsAsync(cancellationToken).ConfigureAwait(false);
    }

    // MARK: First sync

    /// <summary>
    /// Connects the account to its mailbox: the newest 100 Inbox headers first (what the user sees), then Trash and Spam; the All Mail
    /// backfill continues in the background (<see cref="StartBackfill"/>).
    /// </summary>
    private async Task InitialSyncAsync(CancellationToken cancellationToken)
    {
        var names = Names;
        var status = await Server.SelectAsync(names.AllMail, cancellationToken).ConfigureAwait(false);
        lock (_gate)
        {
            _allMailCount = status.Exists;
        }

        var state = new MailboxSyncState(AccountId, names.AllMail, status.UidValidity, status.UidNext, status.HighestModSeq, null, Clock.Now());
        var started = Clock.Now();
        var inbox = await Server.SearchRawAsync(names.AllMail, "in:inbox", cancellationToken).ConfigureAwait(false);
        var newest = inbox.Count > Config.FirstPaintCount ? inbox.Skip(inbox.Count - Config.FirstPaintCount).ToList() : inbox.ToList();
        if (newest.Count > 0)
        {
            var records = await Server.FetchHeadersAsync(names.AllMail, ImapUidRange.Compress(newest), cancellationToken).ConfigureAwait(false);
            var summary = await IngestAsync(records, inAllMail: true, binLabel: null, cancellationToken).ConfigureAwait(false);
            Emit(new SyncEventKind.ThreadsChanged(summary.ThreadIds.ToValueList()));
        }

        await Store.SetMailboxSyncStateAsync(state, cancellationToken).ConfigureAwait(false);
        Log($"first paint messages={newest.Count} seconds={(Clock.Now() - started).TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture)}");
        _heartbeat.Beat();
        await SyncBinsAsync(force: true, cancellationToken).ConfigureAwait(false);
        lock (_gate)
        {
            _lastSweep = Clock.Now();
        }
    }

    // MARK: Incremental

    private async Task IncrementalSyncAsync(MailboxSyncState stored, CancellationToken cancellationToken)
    {
        var names = Names;
        var state = stored;
        var status = await Server.SelectAsync(names.AllMail, cancellationToken).ConfigureAwait(false);
        lock (_gate)
        {
            _allMailCount = status.Exists;
        }

        if (status.UidValidity is { } validity && state.UidValidity is { } old && validity != old)
        {
            // Every stored UID is stale. Messages are keyed by their Gmail id, so a fresh sync re-links them; the sweep removes the rest.
            Log("uidvalidity changed: resync");
            await Store.RemoveMailboxSyncStateAsync(AccountId, names.AllMail, cancellationToken).ConfigureAwait(false);
            foreach (var bin in new[] { names.Trash, names.Spam })
            {
                await Store.RemoveMailboxSyncStateAsync(AccountId, bin, cancellationToken).ConfigureAwait(false);
            }

            lock (_gate)
            {
                _sweepRequested = true;
            }

            await InitialSyncAsync(cancellationToken).ConfigureAwait(false);
            return;
        }

        var changed = new HashSet<string>(StringComparer.Ordinal);
        var arrived = new List<(MessageHeaderRecord Record, uint Uid)>();
        IReadOnlyList<string> inserted = [];
        if (status.UidNext is { } next && next > (state.UidNext ?? 0))
        {
            RevealCycle();
            var from = state.UidNext ?? 1;
            var fetched = (await Server.FetchHeadersAsync(names.AllMail, [ImapUidRange.From(from)], cancellationToken).ConfigureAwait(false))
                .Where(data => (data.Uid ?? 0) >= from)
                .ToList();
            var summary = await IngestAsync(fetched, inAllMail: true, binLabel: null, cancellationToken).ConfigureAwait(false);
            changed.UnionWith(summary.ThreadIds);
            inserted = summary.InsertedMessageIds;
            var fresh = inserted.ToHashSet(StringComparer.Ordinal);
            foreach (var data in fetched)
            {
                if (HeaderMapping.Record(data, inAllMail: true) is { } record && fresh.Contains(record.MessageId) && data.Uid is { } uid)
                {
                    arrived.Add((record, uid));
                }
            }

            state = state with { UidNext = next };
        }

        if (status.HighestModSeq is { } modSeq)
        {
            if (state.HighestModSeq is { } previous && modSeq > previous)
            {
                RevealCycle();
                changed.UnionWith(await ApplyChangesAsync(previous, cancellationToken).ConfigureAwait(false));
            }

            state = state with { HighestModSeq = modSeq };
        }

        var now = Clock.Now();
        bool sweepDue;
        lock (_gate)
        {
            sweepDue = _sweepRequested || _lastSweep is not { } last || now - last >= Config.SweepInterval;
        }

        await SyncBinsAsync(sweepDue, cancellationToken).ConfigureAwait(false);
        if (sweepDue)
        {
            if (await SweepExpungedAsync(status.Exists, cancellationToken).ConfigureAwait(false))
            {
                RevealCycle();
                Emit(new SyncEventKind.ThreadsChanged(ValueList<string>.Empty));
            }

            lock (_gate)
            {
                _lastSweep = Clock.Now();
                _sweepRequested = false;
            }
        }

        state = state with { UpdatedAt = Clock.Now() };
        await Store.SetMailboxSyncStateAsync(state, cancellationToken).ConfigureAwait(false);
        if (changed.Count > 0)
        {
            RevealCycle();
            Emit(new SyncEventKind.ThreadsChanged(changed.Order(StringComparer.Ordinal).ToValueList()));
        }

        if (inserted.Count > 0)
        {
            await WakeSnoozesForNewMailAsync(inserted, cancellationToken).ConfigureAwait(false);
            await AnnounceNewMailAsync(arrived, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Flags and labels that changed since <paramref name="modSeq"/>: the store takes the server's word, then the user's queued actions go back on top.</summary>
    private async Task<HashSet<string>> ApplyChangesAsync(ulong modSeq, CancellationToken cancellationToken)
    {
        var records = await Server.FetchChangesAsync(Names.AllMail, modSeq, cancellationToken).ConfigureAwait(false);
        var labelsByUid = new Dictionary<uint, IReadOnlyList<string>>();
        foreach (var record in records)
        {
            if (record.Uid is not { } uid || (record.Flags is null && record.Labels is null))
            {
                continue;
            }

            labelsByUid[uid] = LabelMapping.LabelIds(record.Labels ?? [], record.Flags ?? []);
        }

        var threads = new HashSet<string>(StringComparer.Ordinal);
        if (labelsByUid.Count == 0)
        {
            return threads;
        }

        var changes = await Store.SetLabelsAsync(AccountId, labelsByUid, cancellationToken).ConfigureAwait(false);
        var ids = changes.Select(change => change.MessageId).ToHashSet(StringComparer.Ordinal);
        await ReapplyPendingOperationsAsync(ids, cancellationToken).ConfigureAwait(false);
        foreach (var id in ids)
        {
            if (await Store.GetMessageAsync(AccountId, id, cancellationToken).ConfigureAwait(false) is { } message)
            {
                threads.Add(message.ThreadId);
            }
        }

        return threads;
    }

    /// <summary>Messages the server no longer has in All Mail leave the store.</summary>
    private async Task<bool> SweepExpungedAsync(int existing, CancellationToken cancellationToken)
    {
        var remote = (await Server.GetUidsAsync(Names.AllMail, cancellationToken).ConfigureAwait(false)).ToHashSet();

        // An empty answer for a mailbox that has messages is a glitch, not a mass delete.
        if (remote.Count == 0 && existing > 0)
        {
            return false;
        }

        var local = await Store.GetAllMailUidsAsync(AccountId, cancellationToken).ConfigureAwait(false);
        var gone = local.Where(uid => !remote.Contains(uid)).ToList();
        if (gone.Count == 0)
        {
            return false;
        }

        var deleted = await Store.DeleteMessagesByUidAsync(AccountId, gone, cancellationToken).ConfigureAwait(false);
        Log($"sweep deleted={deleted}");
        return deleted > 0;
    }

    // MARK: Trash and Spam

    /// <summary>Trash and Spam are not in All Mail: each is diffed by Gmail message id (they are small) whenever its UIDNEXT moved, or on <paramref name="force"/>.</summary>
    internal async Task SyncBinsAsync(bool force, CancellationToken cancellationToken)
    {
        var names = Names;
        var changed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (label, mailbox) in new[] { (SystemLabel.Trash, names.Trash), (SystemLabel.Spam, names.Spam) })
        {
            var status = await Server.SelectAsync(mailbox, cancellationToken).ConfigureAwait(false);
            var state = await Store.GetMailboxSyncStateAsync(AccountId, mailbox, cancellationToken).ConfigureAwait(false);
            var moved = state is null || state.UidNext != status.UidNext || state.UidValidity != status.UidValidity;
            if (!moved && !force)
            {
                continue;
            }

            var identities = await Server.FetchIdentitiesAsync(mailbox, cancellationToken).ConfigureAwait(false);
            var serverIds = new Dictionary<string, uint>(StringComparer.Ordinal);
            foreach (var item in identities)
            {
                if (item.GmMsgIdHex is { } id && item.Uid is { } uid)
                {
                    serverIds[id] = uid;
                }
            }

            var known = (await Store.GetMessageIdsByLabelAsync(AccountId, label, cancellationToken).ConfigureAwait(false)).ToHashSet(StringComparer.Ordinal);
            var removed = known.Where(id => !serverIds.ContainsKey(id)).ToList();
            if (removed.Count > 0)
            {
                var withUid = await Store.GetAllMailUidsAsync(AccountId, removed, cancellationToken).ConfigureAwait(false);
                foreach (var id in removed)
                {
                    if (await Store.GetMessageAsync(AccountId, id, cancellationToken).ConfigureAwait(false) is { } message)
                    {
                        changed.Add(message.ThreadId);
                    }
                }

                if (withUid.Count > 0)
                {
                    await Store.ModifyLabelsAsync(AccountId, [.. withUid.Keys], [], [label], cancellationToken).ConfigureAwait(false);
                }

                var orphans = removed.Where(id => !withUid.ContainsKey(id)).ToList();
                if (orphans.Count > 0)
                {
                    await Store.DeleteMessagesAsync(AccountId, orphans, cancellationToken).ConfigureAwait(false);
                }
            }

            var added = serverIds.Where(pair => !known.Contains(pair.Key)).Select(pair => pair.Value).Order().ToList();
            if (added.Count > 0)
            {
                var records = await Server.FetchHeadersAsync(mailbox, ImapUidRange.Compress(added), cancellationToken).ConfigureAwait(false);
                var summary = await IngestAsync(records, inAllMail: false, binLabel: label, cancellationToken).ConfigureAwait(false);
                changed.UnionWith(summary.ThreadIds);
            }

            await Store.SetMailboxSyncStateAsync(
                new MailboxSyncState(AccountId, mailbox, status.UidValidity, status.UidNext, status.HighestModSeq, null, Clock.Now()),
                cancellationToken).ConfigureAwait(false);
            _heartbeat.Beat();
        }

        if (changed.Count > 0)
        {
            RevealCycle();
            Emit(new SyncEventKind.ThreadsChanged(changed.Order(StringComparer.Ordinal).ToValueList()));
        }
    }

    // MARK: Ingest

    private static readonly HeaderUpsertSummary NothingIngested = new([], 0, new HashSet<string>());

    /// <summary>Maps fetched headers to records and stores them; the user's queued actions go back on top of the server's labels.</summary>
    internal async Task<HeaderUpsertSummary> IngestAsync(
        IReadOnlyList<ImapFetchData> data, bool inAllMail, string? binLabel, CancellationToken cancellationToken)
    {
        var records = data.Select(item => HeaderMapping.Record(item, inAllMail, binLabel)).OfType<MessageHeaderRecord>().ToList();
        if (records.Count == 0)
        {
            return NothingIngested;
        }

        var summary = await Store.UpsertHeadersAsync(AccountId, records, cancellationToken).ConfigureAwait(false);
        await ReapplyPendingOperationsAsync(records.Select(record => record.MessageId).ToHashSet(StringComparer.Ordinal), cancellationToken).ConfigureAwait(false);
        var senders = records.Select(record => record.From?.Email).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        QueueSenderRefresh(senders);
        _heartbeat.Beat();
        return summary;
    }

    /// <summary>A refetched message carries the server's labels, which do not include the user's queued actions yet: put them back.</summary>
    internal async Task ReapplyPendingOperationsAsync(ISet<string>? touching, CancellationToken cancellationToken)
    {
        foreach (var operation in await Store.GetPendingOperationsAsync(AccountId, cancellationToken).ConfigureAwait(false))
        {
            foreach (var change in operation.Changes)
            {
                if (touching is null || touching.Contains(change.MessageId))
                {
                    await Store.ModifyLabelsAsync(AccountId, [change.MessageId], change.Add, change.Remove, cancellationToken).ConfigureAwait(false);
                }
            }
        }
    }

    // MARK: New mail

    /// <summary>A notification (and login-code detection) for each new unread Inbox message: the start of each is read, so the text is there.</summary>
    private async Task AnnounceNewMailAsync(IReadOnlyList<(MessageHeaderRecord Record, uint Uid)> arrived, CancellationToken cancellationToken)
    {
        var inboxArrivals = arrived.Where(item => item.Record.LabelIds.Contains(SystemLabel.Inbox)).Take(Config.Prefetch.NewMailFullLimit).ToList();
        var fresh = arrived
            .Where(item => item.Record.LabelIds.Contains(SystemLabel.Inbox) && item.Record.LabelIds.Contains(SystemLabel.Unread))
            .Take(Config.Prefetch.NewMailFullLimit)
            .ToList();
        if (fresh.Count == 0 && inboxArrivals.Count == 0)
        {
            return;
        }

        IReadOnlyDictionary<uint, byte[]> texts = new Dictionary<uint, byte[]>();
        try
        {
            texts = await Server.FetchMessagesAsync(Names.AllMail, [.. fresh.Select(item => item.Uid)], Config.CodePrefixBytes, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            Log("new mail text failed: " + SyncFailure.LogText(error));
        }

        var storedWhole = new HashSet<string>(StringComparer.Ordinal);
        var messages = new List<NewMessage>();
        var snippets = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (record, uid) in fresh)
        {
            var snippet = string.Empty;
            var text = string.Empty;
            if (texts.TryGetValue(uid, out var data) && TryParse(data) is { } content)
            {
                var plain = content.PlainText;
                text = plain.Length > 4_000 ? plain[..4_000] : plain;
                snippet = Snippet(text);
                if (snippet.Length > 0)
                {
                    snippets[record.MessageId] = snippet;
                }

                if (data.Length < Config.CodePrefixBytes)
                {
                    await BestEffort.TryAsync(() => StoreBodyAsync(record.MessageId, data, cancellationToken)).ConfigureAwait(false);
                    _ = storedWhole.Add(record.MessageId);
                }
            }

            messages.Add(new NewMessage(
                record.MessageId, record.ThreadId, record.From?.Name, record.From?.Email, record.Subject, snippet, text, record.InternalDate));
        }

        await BestEffort.TryAsync(() => Store.UpdateSnippetsAsync(AccountId, snippets, cancellationToken)).ConfigureAwait(false);
        Emit(new SyncEventKind.ThreadsChanged(messages.Select(message => message.ThreadId).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToValueList()));
        Emit(new SyncEventKind.NewMessages(messages.ToValueList()));
        await DownloadArrivalsAsync(inboxArrivals.Where(item => !storedWhole.Contains(item.Record.MessageId)).ToList(), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Messages downloaded per round trip on arrival: the newest come first and show up in the list's store before the rest.</summary>
    private const int ArrivalBatch = 5;

    /// <summary>
    /// After the announcement: the full body of each new Inbox message, newest first, so opening it (from the list or the notification) needs
    /// no network. Foreground priority (the user is likely to open it); a message over <c>NewMailFullMaxBytes</c> is left to the click.
    /// Each batch emits <c>ThreadsChanged</c> for the threads it stored.
    /// </summary>
    private async Task DownloadArrivalsAsync(IReadOnlyList<(MessageHeaderRecord Record, uint Uid)> pending, CancellationToken cancellationToken)
    {
        var wanted = pending
            .Where(item => item.Record.SizeEstimate <= Config.Prefetch.NewMailFullMaxBytes)
            .OrderByDescending(item => item.Record.InternalDate)
            .ToList();
        if (wanted.Count == 0)
        {
            return;
        }

        using var priority = ImapPriority.Foreground();
        EnterForeground();
        try
        {
            foreach (var batch in wanted.Chunk(ArrivalBatch))
            {
                try
                {
                    var stored = await DownloadBodiesAsync([.. batch.Select(item => item.Record.MessageId)], cancellationToken).ConfigureAwait(false);
                    if (stored.Count > 0)
                    {
                        var threads = batch.Where(item => stored.Contains(item.Record.MessageId)).Select(item => item.Record.ThreadId)
                            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToValueList();
                        Emit(new SyncEventKind.ThreadsChanged(threads));
                    }
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    // The click path downloads it later; one failure does not stop the cycle.
                    Log("new mail full body failed: " + SyncFailure.LogText(error));
                    return;
                }
            }
        }
        finally
        {
            LeaveForeground();
        }
    }

    private static MessageContent? TryParse(byte[] raw)
    {
        try
        {
            return MessageReader.ParseRaw(raw);
        }
        catch (MimeException)
        {
            return null;
        }
    }

    /// <summary>The first 200 characters of a message's text, on one line.</summary>
    internal static string Snippet(string text)
    {
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var joined = string.Join(' ', words);
        return joined.Length > 200 ? joined[..200] : joined;
    }

    // MARK: Backfill

    internal void StartBackfill()
    {
        lock (_gate)
        {
            if (!Config.BackfillEnabled || _backfillTask is not null || _stopped || _stop.IsCancellationRequested)
            {
                return;
            }

            _backfillTask = Task.Run(
                async () =>
                {
                    try
                    {
                        await RunBackfillAsync(_stop.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        // Stopped.
                    }
                    finally
                    {
                        lock (_gate)
                        {
                            _backfillTask = null;
                        }
                    }
                },
                CancellationToken.None);
        }
    }

    /// <summary>Waits for the backfill to end (for tests).</summary>
    internal async Task BackfillToCompletionAsync()
    {
        Task? task;
        lock (_gate)
        {
            task = _backfillTask;
        }

        if (task is not null)
        {
            await task.ConfigureAwait(false);
        }
    }

    /// <summary>All Mail headers newest to oldest, in UID ranges, several FETCH commands pipelined per step. <c>backfill_low_uid</c> makes it resumable.</summary>
    private async Task RunBackfillAsync(CancellationToken cancellationToken)
    {
        var names = Names;
        if (await BestEffort.TryAsync(() => Store.GetMailboxSyncStateAsync(AccountId, names.AllMail, cancellationToken)).ConfigureAwait(false) is not { UidNext: { } uidNext } state)
        {
            return;
        }

        if (state.BackfillLowUid is <= 1)
        {
            return;
        }

        var upper = (long)(state.BackfillLowUid ?? uidNext) - 1;
        if (upper < 1)
        {
            return;
        }

        var done = (await BestEffort.TryAsync(() => Store.GetAllMailUidsAsync(AccountId, cancellationToken)).ConfigureAwait(false))?.Count ?? 0;
        int allMail;
        lock (_gate)
        {
            allMail = _allMailCount;
        }

        var total = Math.Max(allMail, done);
        var started = Clock.Now();
        Log($"backfill start total={total} from={upper}");
        while (upper >= 1 && !cancellationToken.IsCancellationRequested)
        {
            var ranges = new List<ImapUidRange>();
            var cursor = upper;
            while (ranges.Count < Config.BackfillWindows && cursor >= 1)
            {
                var lower = Math.Max(1, cursor - Config.BackfillBatch + 1);
                ranges.Add(new ImapUidRange((uint)lower, (uint)cursor));
                cursor = lower - 1;
            }

            try
            {
                // One window per gate hold: the connection is released between windows so a waiting foreground request is served first.
                var records = new List<ImapFetchData>();
                foreach (var range in ranges)
                {
                    records.AddRange(await Server.FetchHeadersAsync(names.AllMail, [range], cancellationToken).ConfigureAwait(false));
                }

                var summary = await IngestAsync(records, inAllMail: true, binLabel: null, cancellationToken).ConfigureAwait(false);
                done += summary.InsertedMessageIds.Count;
                upper = cursor;
                state = state with { BackfillLowUid = (uint)(cursor + 1) };
                await Store.SetMailboxSyncStateAsync(state, cancellationToken).ConfigureAwait(false);
                Emit(new SyncEventKind.Progress(Math.Min(done, total), total));
                if (summary.ThreadIds.Count > 0)
                {
                    Emit(new SyncEventKind.ThreadsChanged(summary.ThreadIds.ToValueList()));
                }
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                Log("backfill stopped: " + SyncFailure.LogText(error));
                Emit(new SyncEventKind.Progress(total, total));
                if (SyncFailure.From(error) is SyncFailure.LoginExpired)
                {
                    SetStatus(new AccountSyncStatus.LoginExpired());
                }

                return;
            }

            // The gate already serves foreground work first; only pause when the user is busy, so an idle backfill loses no time.
            if (ForegroundBusy > 0)
            {
                await SleepQuietlyAsync(TimeSpan.FromMilliseconds(50), cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await Task.Yield();
            }
        }

        Emit(new SyncEventKind.Progress(total, total));
        Log($"backfill done messages={done} seconds={(Clock.Now() - started).TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture)}");
    }

    // MARK: IDLE

    internal void StartIdle()
    {
        lock (_gate)
        {
            if (_idleTask is not null || !Config.IdleEnabled || _stopped || _stop.IsCancellationRequested)
            {
                return;
            }

            _idleTask = Task.Run(
                async () =>
                {
                    try
                    {
                        await RunIdleAsync(_stop.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        // Stopped.
                    }
                    finally
                    {
                        lock (_gate)
                        {
                            _idleTask = null;
                        }
                    }
                },
                CancellationToken.None);
        }
    }

    /// <summary>
    /// IDLE on the Inbox: any EXISTS, EXPUNGE or FETCH starts a (quiet) cycle. A dropped connection is reopened with a growing wait; a
    /// refused password ends it (the cycle reports it).
    /// </summary>
    private async Task RunIdleAsync(CancellationToken cancellationToken)
    {
        var failures = 0;
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await Server.IdleAsync(
                    Names.Inbox,
                    imapEvent =>
                    {
                        failures = 0;
                        if (imapEvent.Kind is ImapEventKind.Exists or ImapEventKind.Expunge or ImapEventKind.Fetch)
                        {
                            IdleChanged();
                        }
                    },
                    cancellationToken).ConfigureAwait(false);
                await SleepQuietlyAsync(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                if (SyncFailure.From(error) is SyncFailure.LoginExpired)
                {
                    return;
                }

                failures++;
                await SleepQuietlyAsync(Backoff(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(60), failures), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    // MARK: Bodies

    /// <summary>Where a message can be read from the server: its All Mail UID, or, for one that sits in Trash or Spam, its UID there.</summary>
    internal sealed record Location(string MessageId, string Mailbox, uint Uid);

    internal async Task<IReadOnlyList<Location>> LocateAsync(IReadOnlyList<string> messageIds, CancellationToken cancellationToken)
    {
        var names = Names;
        var known = await Store.GetAllMailUidsAsync(AccountId, messageIds, cancellationToken).ConfigureAwait(false);
        var found = new List<Location>();
        foreach (var id in messageIds)
        {
            if (known.TryGetValue(id, out var uid))
            {
                found.Add(new Location(id, names.AllMail, uid));
            }
        }

        foreach (var id in messageIds)
        {
            if (known.ContainsKey(id) || HeaderMapping.DecimalId(id) is not { } decimalId)
            {
                continue;
            }

            foreach (var bin in new[] { names.Trash, names.Spam })
            {
                var uids = await Server.SearchMessageIdAsync(bin, decimalId, cancellationToken).ConfigureAwait(false);
                if (uids.Count > 0)
                {
                    found.Add(new Location(id, bin, uids[0]));
                    break;
                }
            }
        }

        return found;
    }

    /// <summary>Downloads the full messages and stores them. Returns the ids stored.</summary>
    internal async Task<IReadOnlyList<string>> DownloadBodiesAsync(IReadOnlyList<string> messageIds, CancellationToken cancellationToken)
    {
        if (messageIds.Count == 0)
        {
            return [];
        }

        var stored = new List<string>();
        var locations = await LocateAsync(messageIds, cancellationToken).ConfigureAwait(false);
        foreach (var group in locations.GroupBy(location => location.Mailbox, StringComparer.Ordinal))
        {
            var bodies = await Server.FetchMessagesAsync(group.Key, [.. group.Select(location => location.Uid)], prefix: null, cancellationToken).ConfigureAwait(false);
            foreach (var location in group)
            {
                if (!bodies.TryGetValue(location.Uid, out var data))
                {
                    continue;
                }

                await StoreBodyAsync(location.MessageId, data, cancellationToken).ConfigureAwait(false);
                stored.Add(location.MessageId);
                _heartbeat.Beat();
            }
        }

        return stored;
    }

    /// <summary>Stores a message's bytes, its attachment list, its text for search and (when it has none yet) its snippet.</summary>
    internal async Task StoreBodyAsync(string messageId, byte[] raw, CancellationToken cancellationToken)
    {
        await Store.StoreBodyAsync(AccountId, messageId, BodyFormat.Full, raw, Clock.Now(), cancellationToken).ConfigureAwait(false);
        if (TryParse(raw) is not { } content)
        {
            return;
        }

        var attachments = content.Attachments
            .Select(item => new ModelAttachment(item.PartId, item.Filename ?? string.Empty, item.ContentType, item.Size, item.ContentId, item.Disposition == Disposition.Inline))
            .ToList();
        await Store.SetAttachmentsAsync(AccountId, messageId, attachments, cancellationToken).ConfigureAwait(false);
        var text = content.PlainText;
        if (text.Length == 0)
        {
            return;
        }

        await Store.IndexBodyTextAsync(AccountId, messageId, text, cancellationToken).ConfigureAwait(false);
        if (await Store.GetMessageAsync(AccountId, messageId, cancellationToken).ConfigureAwait(false) is { Snippet.Length: 0 })
        {
            await Store.UpdateSnippetsAsync(AccountId, new Dictionary<string, string> { [messageId] = Snippet(text) }, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Makes sure the bodies of a conversation are stored (the reader needs them): the list only has headers. Runs ahead of the prefetch,
    /// and fails at <c>ThreadOpenDeadline</c>; what the store already has stays readable.
    /// </summary>
    public async Task LoadFullThreadAsync(string threadId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(threadId);
        var messages = await Store.GetMessagesAsync(AccountId, threadId, cancellationToken).ConfigureAwait(false);
        var missing = new List<string>();
        foreach (var message in messages)
        {
            if (await Store.GetBodyAsync(AccountId, message.Id, BodyFormat.Full, cancellationToken).ConfigureAwait(false) is null)
            {
                missing.Add(message.Id);
            }
        }

        if (missing.Count == 0)
        {
            return;
        }

        // Newest first: the message the user clicked is usually the newest, so it is stored (and announced) alone before the rest.
        var newestFirst = messages.Where(message => missing.Contains(message.Id)).OrderByDescending(message => message.InternalDate).Select(message => message.Id).ToList();
        using var priority = ImapPriority.Foreground();
        EnterForeground();
        try
        {
            var started = Clock.Now();
            Log("full thread start");
            try
            {
                await SyncDeadline.RunAsync(
                    Clock,
                    Config.ThreadOpenDeadline,
                    heartbeat: null,
                    async token =>
                    {
                        var first = await DownloadBodiesAsync([newestFirst[0]], token).ConfigureAwait(false);
                        if (first.Count > 0 && newestFirst.Count > 1)
                        {
                            Emit(new SyncEventKind.ThreadsChanged([threadId]));
                        }

                        return newestFirst.Count > 1
                            ? await DownloadBodiesAsync(newestFirst.Skip(1).ToList(), token).ConfigureAwait(false)
                            : first;
                    },
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error)
            {
                Log("full thread failed: " + SyncFailure.LogText(error));
                throw;
            }

            Log($"full thread done seconds={(Clock.Now() - started).TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture)}");
            Emit(new SyncEventKind.ThreadsChanged([threadId]));
        }
        finally
        {
            LeaveForeground();
        }
    }

    /// <summary>The message as the server holds it (RFC 822 source): the stored copy, or downloaded now.</summary>
    public async Task<byte[]> RawMessageAsync(string messageId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messageId);
        if (await Store.GetBodyAsync(AccountId, messageId, BodyFormat.Full, cancellationToken).ConfigureAwait(false) is { } cached)
        {
            return cached;
        }

        using var priority = ImapPriority.Foreground();
        EnterForeground();
        try
        {
            await SyncDeadline.RunAsync(
                Clock,
                Config.OperationDeadline,
                heartbeat: null,
                async token => await DownloadBodiesAsync([messageId], token).ConfigureAwait(false),
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            LeaveForeground();
        }

        return await Store.GetBodyAsync(AccountId, messageId, BodyFormat.Full, cancellationToken).ConfigureAwait(false)
            ?? throw SyncException.Invalid("the message is not on the server");
    }

    /// <summary>The bytes of an attachment part (its MIME part path): the cached copy, or cut out of the message and cached.</summary>
    public async Task<byte[]> AttachmentBytesAsync(string messageId, string partId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messageId);
        ArgumentNullException.ThrowIfNull(partId);
        if (await BestEffort.TryAsync(() => Store.GetAttachmentDataAsync(AccountId, messageId, partId, cancellationToken)).ConfigureAwait(false) is { } cached)
        {
            return cached;
        }

        var raw = await RawMessageAsync(messageId, cancellationToken).ConfigureAwait(false);
        var bytes = MessageReader.ExtractPart(raw, partId);
        await BestEffort.TryAsync(() => Store.StoreAttachmentDataAsync(AccountId, messageId, partId, bytes, cancellationToken)).ConfigureAwait(false);
        return bytes;
    }

    private void EnterForeground()
    {
        lock (_gate)
        {
            _foregroundBusy++;
        }
    }

    private void LeaveForeground()
    {
        lock (_gate)
        {
            _foregroundBusy--;
        }
    }

    // MARK: Lists

    /// <summary>
    /// A mailbox or label was opened. Everything the backfill has reached is already local; for a label whose messages are still behind
    /// it, the newest ones are fetched now (<c>X-GM-RAW</c>). Returns <c>null</c> when there was nothing to do.
    /// </summary>
    public async Task<MailboxPageResult?> OpenMailboxAsync(string labelId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(labelId);
        lock (_gate)
        {
            if (_openingMailboxes.Contains(labelId))
            {
                return null;
            }
        }

        if (!await IsBehindBackfillAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        lock (_gate)
        {
            if (!_openingMailboxes.Add(labelId))
            {
                return null;
            }

            _foregroundBusy++;
        }

        using var priority = ImapPriority.Foreground();
        try
        {
            NoteUserActivity();
            return await TimedPageLoadAsync(labelId, skipping: 0, "open mailbox", cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            lock (_gate)
            {
                _openingMailboxes.Remove(labelId);
                _foregroundBusy--;
            }
        }
    }

    /// <summary>The list ran out of local rows: while the backfill is still running, the next older messages of the label are fetched ahead of it.</summary>
    public async Task<MailboxPageResult> LoadMoreAsync(string mailbox, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mailbox);
        if (!await IsBehindBackfillAsync(cancellationToken).ConfigureAwait(false))
        {
            return new MailboxPageResult([], false);
        }

        using var priority = ImapPriority.Foreground();
        EnterForeground();
        try
        {
            NoteUserActivity();
            var have = (await Store.GetMessageIdsByLabelAsync(
                AccountId, mailbox == SyntheticMailbox.AllMail ? SystemLabel.Inbox : mailbox, cancellationToken).ConfigureAwait(false)).Count;
            return await TimedPageLoadAsync(mailbox, have, "load more", cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            LeaveForeground();
        }
    }

    private async Task<bool> IsBehindBackfillAsync(CancellationToken cancellationToken)
    {
        if (await Store.GetMailboxSyncStateAsync(AccountId, Names.AllMail, cancellationToken).ConfigureAwait(false) is not { } state)
        {
            return false;
        }

        return (state.BackfillLowUid ?? uint.MaxValue) > 1;
    }

    /// <summary>A page load under the operation deadline. A failure, a timeout included, shows in the account's status; success leaves it alone.</summary>
    private async Task<MailboxPageResult> TimedPageLoadAsync(string labelId, int skipping, string what, CancellationToken cancellationToken)
    {
        var started = Clock.Now();
        Log($"{what} start");
        try
        {
            var page = await SyncDeadline.RunAsync(
                Clock,
                Config.OperationDeadline,
                heartbeat: null,
                token => FetchLabelPageAsync(labelId, skipping, token),
                cancellationToken).ConfigureAwait(false);
            Log($"{what} done messages={page.ThreadIds.Count} s={(Clock.Now() - started).TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture)}");
            return page;
        }
        catch (Exception error)
        {
            Log($"{what} failed: {SyncFailure.LogText(error)}");
            if (error is not OperationCanceledException)
            {
                Fail(error);
            }

            throw;
        }
    }

    private async Task<MailboxPageResult> FetchLabelPageAsync(string labelId, int skipping, CancellationToken cancellationToken)
    {
        var names = Names;
        var query = labelId == SyntheticMailbox.AllMail ? string.Empty : RawQuery(labelId);
        var uids = (await Server.SearchRawAsync(names.AllMail, query, cancellationToken).ConfigureAwait(false)).Reverse().ToList();
        var page = uids.Skip(skipping).Take(100).ToList();
        if (page.Count == 0)
        {
            return new MailboxPageResult([], false);
        }

        var records = await Server.FetchHeadersAsync(names.AllMail, ImapUidRange.Compress(page), cancellationToken).ConfigureAwait(false);
        var summary = await IngestAsync(records, inAllMail: true, binLabel: null, cancellationToken).ConfigureAwait(false);
        var threads = summary.ThreadIds.Order(StringComparer.Ordinal).ToList();
        Emit(new SyncEventKind.ThreadsChanged(threads.ToValueList()));
        return new MailboxPageResult(threads, uids.Count > skipping + page.Count);
    }

    internal static string RawQuery(string labelId) => labelId switch
    {
        SystemLabel.Inbox => "in:inbox",
        SystemLabel.Sent => "in:sent",
        SystemLabel.Draft => "in:drafts",
        SystemLabel.Starred => "is:starred",
        SystemLabel.Important => "is:important",
        SystemLabel.Unread => "is:unread",
        _ => "label:\"" + labelId.Replace("\"", string.Empty, StringComparison.Ordinal) + "\"",
    };

    // MARK: Search

    /// <summary><c>UID SEARCH X-GM-RAW</c> on All Mail, answered as header records (newest first).</summary>
    public async Task<IReadOnlyList<MessageHeaderRecord>> SearchRemoteAsync(string query, int limit, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var names = Names;
        var uids = await Server.SearchRawAsync(names.AllMail, query, cancellationToken).ConfigureAwait(false);
        var newest = uids.Count > limit ? uids.Skip(uids.Count - limit).ToList() : uids.ToList();
        if (newest.Count == 0)
        {
            return [];
        }

        var data = await Server.FetchHeadersAsync(names.AllMail, ImapUidRange.Compress(newest), cancellationToken).ConfigureAwait(false);
        return [.. data.Select(item => HeaderMapping.Record(item, inAllMail: true)).OfType<MessageHeaderRecord>().OrderByDescending(record => record.InternalDate)];
    }
}
