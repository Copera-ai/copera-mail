using System.Globalization;
using GNative.Core.Gmail;
using GNative.Core.Gmail.Mapping;
using GNative.Core.Model;
using GNative.Core.Store;

namespace GNative.Core.Sync;

public sealed partial class AccountSync
{
    /// <summary>The headers a list row and the store need; <c>metadata</c> answers carry nothing else.</summary>
    internal static IReadOnlyList<string> ListHeaders { get; } =
    [
        "From", "To", "Cc", "Bcc", "Reply-To", "Subject", "Date", "Message-ID", "In-Reply-To", "References", "List-Id", "Content-Type",
    ];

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

    // MARK: Entry points

    internal async Task SyncMailAsync(CancellationToken cancellationToken)
    {
        if (await Store.GetAccountAsync(AccountId, cancellationToken).ConfigureAwait(false) is null)
        {
            throw SyncException.AccountNotFound();
        }

        var state = await Store.GetSyncStateAsync(AccountId, cancellationToken).ConfigureAwait(false);
        if (state?.HistoryId is { } historyId)
        {
            await IncrementalSyncAsync(historyId, announce: true, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await InitialSyncAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Loads the next page (50 threads by default) of a mailbox, or its first page if it was never opened.
    /// <see cref="MailboxPageResult.HasMore"/> is false once the mailbox is exhausted. A failure or the operation deadline throws and
    /// shows in the account's status.
    /// </summary>
    public async Task<MailboxPageResult> LoadMoreAsync(string mailbox, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(mailbox);

        // The busy count is kept outside the deadline: a load that hangs and is abandoned must still release the prefetch.
        EnterForeground();
        try
        {
            NoteUserActivity();
            return await TimedPageLoadAsync(mailbox, restart: false, "load more", cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            LeaveForeground();
        }
    }

    /// <summary>
    /// The user opened a mailbox or label: reads its first page now (bulk lane, apart from any cycle) if it was never read. Returns the
    /// page, or <c>null</c> when there was nothing to do (already read, or being read).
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

        if (await Store.GetMailboxPageAsync(AccountId, labelId, cancellationToken).ConfigureAwait(false) is not null)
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

        try
        {
            NoteUserActivity();
            return await TimedPageLoadAsync(labelId, restart: true, "open mailbox", cancellationToken).ConfigureAwait(false);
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

    /// <summary>A page load under the operation deadline. A failure, a timeout included, shows in the account's status; success leaves it alone.</summary>
    private async Task<MailboxPageResult> TimedPageLoadAsync(string labelId, bool restart, string what, CancellationToken cancellationToken)
    {
        var started = Clock.Now();
        Log($"{what} start label={labelId}");
        try
        {
            var page = await SyncDeadline.RunAsync(
                Clock,
                Config.OperationDeadline,
                heartbeat: null,
                token => LoadPageAsync(labelId, restart, force: false, token),
                cancellationToken).ConfigureAwait(false);
            Log($"{what} done label={labelId} threads={page.ThreadIds.Count} s={(Clock.Now() - started).TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture)}");
            return page;
        }
        catch (Exception error)
        {
            Log($"{what} failed label={labelId}: {SyncFailure.LogText(error)}");
            if (error is not OperationCanceledException)
            {
                Fail(error);
            }

            throw;
        }
    }

    // MARK: Initial sync

    private async Task InitialSyncAsync(CancellationToken cancellationToken)
    {
        var profile = await Client.GetProfileAsync(cancellationToken).ConfigureAwait(false);
        var startId = GmailThreadMapper.ParseId(profile.HistoryId) ?? throw SyncException.MissingHistoryId();
        await SyncLabelsAsync(cancellationToken).ConfigureAwait(false);
        foreach (var labelId in Config.InitialMailboxes)
        {
            await LoadPageAsync(labelId, restart: true, force: false, cancellationToken).ConfigureAwait(false);
        }

        // The id is taken before the listing, so the history pass that follows covers anything that changed meanwhile.
        await Store.SetSyncStateAsync(new SyncState(AccountId, startId, Clock.Now()), cancellationToken).ConfigureAwait(false);
        await IncrementalSyncAsync(startId, announce: false, cancellationToken).ConfigureAwait(false);
    }

    // MARK: Pages

    /// <param name="labelId">The mailbox: a label id or <see cref="SyntheticMailbox.AllMail"/>.</param>
    /// <param name="restart">Read the first page again (the first sync, a resync) instead of continuing from the stored token.</param>
    /// <param name="force">Refetch threads the store already has (a resync).</param>
    /// <param name="cancellationToken">Cancels the load.</param>
    internal async Task<MailboxPageResult> LoadPageAsync(string labelId, bool restart, bool force, CancellationToken cancellationToken)
    {
        string? token = null;
        if (!restart && await Store.GetMailboxPageAsync(AccountId, labelId, cancellationToken).ConfigureAwait(false) is { } stored)
        {
            if (stored.NextPageToken is not { } next)
            {
                return new MailboxPageResult([], false);
            }

            token = next;
        }

        var isBin = labelId is SystemLabel.Trash or SystemLabel.Spam;
        var size = restart ? Config.FirstPageSize ?? Config.PageSize : Config.PageSize;

        // All Mail is the listing with no label: Gmail leaves Spam and Trash out of it unless asked.
        string[] labels = labelId == SyntheticMailbox.AllMail ? [] : [labelId];
        var list = await Client.ListThreadsAsync(
            new ListParams { LabelIds = labels, MaxResults = size, PageToken = token, IncludeSpamTrash = isBin },
            cancellationToken).ConfigureAwait(false);
        var ids = list.Threads.Select(thread => thread.Id).ToList();
        var missing = new List<string>();
        foreach (var id in ids)
        {
            if (force || await Store.GetThreadAsync(AccountId, id, cancellationToken).ConfigureAwait(false) is null)
            {
                missing.Add(id);
            }
        }

        await DownloadAsync(missing, forceFull: false, cancellationToken).ConfigureAwait(false);
        await Store.SetMailboxPageAsync(new MailboxSyncPage(AccountId, labelId, list.NextPageToken, Clock.Now()), cancellationToken).ConfigureAwait(false);
        _heartbeat.Beat();
        Emit(new SyncEventKind.ThreadsChanged(ids.ToValueList()));
        return new MailboxPageResult(ids, list.NextPageToken is not null);
    }

    // MARK: Labels

    /// <summary><c>labels.list</c>, written only when it differs from the store. Returns whether it changed.</summary>
    internal async Task<bool> SyncLabelsAsync(CancellationToken cancellationToken)
    {
        var remote = (await Client.ListLabelsAsync(cancellationToken).ConfigureAwait(false))
            .Where(label => label.Id is not null)
            .Select(label => new Label(
                label.Id!,
                AccountId,
                label.Name,
                label.Type == "system" ? LabelKind.System : LabelKind.User,
                label.Color?.BackgroundColor,
                label.Color?.TextColor,
                ListVisibility(label.LabelListVisibility),
                label.MessageListVisibility == "hide" ? MessageListVisibility.Hide : MessageListVisibility.Show))
            .ToList();
        var local = await Store.GetLabelsAsync(AccountId, cancellationToken).ConfigureAwait(false);
        if (new HashSet<Label>(remote).SetEquals(local))
        {
            return false;
        }

        await Store.ReplaceLabelsAsync(AccountId, remote, cancellationToken).ConfigureAwait(false);
        Emit(new SyncEventKind.LabelsChanged());
        return true;
    }

    private static LabelListVisibility ListVisibility(string? value) => value switch
    {
        "labelHide" => LabelListVisibility.Hide,
        "labelShowIfUnread" => LabelListVisibility.ShowIfUnread,
        _ => LabelListVisibility.Show,
    };

    // MARK: Downloading threads

    /// <summary>
    /// <c>threads.get</c> for each id, a few at a time, written to the store. A thread that vanished (404) is skipped.
    /// Pages download as <c>metadata</c> (headers, snippet and labels: 40 quota units instead of 120) and in the bulk quota lane; a thread
    /// whose bodies are already stored is refetched in full, so a change to it does not drop them. <paramref name="forceFull"/> (a
    /// conversation being opened) downloads the bodies in the interactive lane and reports no count. Reports "done of total" as threads land.
    /// </summary>
    internal async Task<IReadOnlyList<string>> DownloadAsync(IReadOnlyList<string> threadIds, bool forceFull, CancellationToken cancellationToken)
    {
        if (threadIds.Count == 0)
        {
            return [];
        }

        // A conversation being opened is the user's own work, not a sync: it never turns a quiet poll cycle into a visible "Syncing...".
        if (!forceFull)
        {
            RevealCycle();
        }

        var formats = new Dictionary<string, MessageFormat>();
        foreach (var id in threadIds)
        {
            formats[id] = forceFull || await HasStoredBodiesAsync(id, cancellationToken).ConfigureAwait(false) ? MessageFormat.Full : MessageFormat.Metadata;
        }

        var lane = forceFull ? QuotaLane.Interactive : QuotaLane.Bulk;
        var reports = !forceFull;
        var stored = new List<string>();
        var senders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var done = 0;
        try
        {
            await Parallel.ForEachAsync(
                threadIds,
                new ParallelOptions { MaxDegreeOfParallelism = Math.Max(Config.DownloadConcurrency, 1), CancellationToken = cancellationToken },
                async (id, token) =>
                {
                    var format = formats[id];
                    var thread = await QuotaLanes.RunAsync(lane, () => FetchThreadAsync(Client, id, format, token)).ConfigureAwait(false);
                    if (thread is not null && await StoreThreadAsync(thread, format == MessageFormat.Full, token).ConfigureAwait(false) is { } messages)
                    {
                        lock (stored)
                        {
                            stored.Add(thread.Id);
                            foreach (var message in messages)
                            {
                                if (message.From is { } from)
                                {
                                    senders.Add(from.Email);
                                }
                            }
                        }
                    }

                    var count = Interlocked.Increment(ref done);
                    _heartbeat.Beat();
                    if (reports)
                    {
                        Emit(new SyncEventKind.Progress(count, threadIds.Count));
                    }
                }).ConfigureAwait(false);
        }
        finally
        {
            // An error or a cancellation leaves the count short: tell the UI the download is over so it never shows a stale "N of M".
            if (reports && Volatile.Read(ref done) < threadIds.Count)
            {
                Emit(new SyncEventKind.Progress(threadIds.Count, threadIds.Count));
            }
        }

        await ReapplyPendingOperationsAsync(null, cancellationToken).ConfigureAwait(false);
        QueueSenderRefresh(senders);
        return stored;
    }

    private async Task<bool> HasStoredBodiesAsync(string threadId, CancellationToken cancellationToken)
    {
        var messages = await BestEffort.TryAsync(() => Store.GetMessagesAsync(AccountId, threadId, cancellationToken)).ConfigureAwait(false);
        if (messages is null)
        {
            return false;
        }

        foreach (var message in messages)
        {
            var body = await BestEffort.TryAsync(() => Store.GetBodyAsync(AccountId, message.Id, BodyFormat.Full, cancellationToken)).ConfigureAwait(false);
            if (body is not null)
            {
                return true;
            }
        }

        return false;
    }

    internal static async Task<GmailThread?> FetchThreadAsync(GmailClient client, string id, MessageFormat format, CancellationToken cancellationToken)
    {
        try
        {
            return await client.GetThreadAsync(id, format, ListHeaders, cancellationToken).ConfigureAwait(false);
        }
        catch (GmailException error) when (error.Status == 404)
        {
            return null;
        }
    }

    /// <summary>
    /// Makes sure the bodies of a conversation are stored (the reader needs them): a thread listed from a page has only its headers and
    /// snippet. Runs in the interactive quota lane, so opening a conversation never waits behind a page download. Fails at
    /// <c>ThreadOpenDeadline</c>; what the store already has stays readable.
    /// </summary>
    public async Task LoadFullThreadAsync(string threadId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(threadId);
        var messages = await Store.GetMessagesAsync(AccountId, threadId, cancellationToken).ConfigureAwait(false);
        var complete = messages.Count > 0;
        foreach (var message in messages)
        {
            if (await Store.GetBodyAsync(AccountId, message.Id, BodyFormat.Full, cancellationToken).ConfigureAwait(false) is null)
            {
                complete = false;
                break;
            }
        }

        if (complete)
        {
            return;
        }

        EnterForeground();
        try
        {
            var started = Clock.Now();
            Log($"full thread start thread={threadId}");
            try
            {
                // Only the deadline ends a hung fetch; the footer is never involved (no status, no count), so nothing is left on screen.
                await SyncDeadline.RunAsync(
                    Clock,
                    Config.ThreadOpenDeadline,
                    heartbeat: null,
                    async token => await DownloadAsync([threadId], forceFull: true, token).ConfigureAwait(false),
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error)
            {
                Log($"full thread failed thread={threadId}: {SyncFailure.LogText(error)}");
                throw;
            }

            Log($"full thread done thread={threadId} seconds={(Clock.Now() - started).TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture)}");
            Emit(new SyncEventKind.ThreadsChanged([threadId]));
        }
        finally
        {
            LeaveForeground();
        }
    }

    /// <summary>
    /// Writes a thread: its messages and, for a <c>full</c> answer, a copy of each message's JSON as the offline body and the plain-text
    /// index. Returns the messages stored, or <c>null</c> when the thread had none.
    /// </summary>
    internal async Task<IReadOnlyList<Message>?> StoreThreadAsync(GmailThread thread, bool full, CancellationToken cancellationToken)
    {
        var messages = GmailThreadMapper.Messages(thread, AccountId);
        if (messages.Count == 0)
        {
            return null;
        }

        await Store.UpsertThreadAsync(AccountId, thread.Id, messages, GmailThreadMapper.ParseId(thread.HistoryId), replacing: true, cancellationToken).ConfigureAwait(false);
        if (!full)
        {
            return messages;
        }

        foreach (var raw in thread.Messages ?? [])
        {
            await Store.StoreBodyAsync(AccountId, raw.Id, BodyFormat.Full, GmailJson.Serialize(raw), Clock.Now(), cancellationToken).ConfigureAwait(false);
            var text = GmailThreadMapper.PlainText(raw.Payload);
            if (text.Length > 0)
            {
                await Store.IndexBodyTextAsync(AccountId, raw.Id, text, cancellationToken).ConfigureAwait(false);
            }
        }

        return messages;
    }

    /// <summary>A refetched thread carries Gmail's labels, which do not include the user's queued actions yet: put them back.</summary>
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
}
