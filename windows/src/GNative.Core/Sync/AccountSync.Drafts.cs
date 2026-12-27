using GNative.Core.Imap;
using GNative.Core.Mail;
using GNative.Core.Mime;
using GNative.Core.Model;

namespace GNative.Core.Sync;

public sealed partial class AccountSync
{
    // MARK: Local edits

    /// <summary>Saves a draft locally (it shows in Drafts at once) and queues its upload.</summary>
    public async Task SaveDraftAsync(Draft draft, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var stored = draft;
        if (await Store.GetDraftAsync(AccountId, draft.Id, cancellationToken).ConfigureAwait(false) is { } existing)
        {
            // The caller edits text; the link to the Gmail copy stays.
            stored = draft with
            {
                RemoteId = draft.RemoteId ?? existing.RemoteId,
                MessageId = draft.MessageId ?? existing.MessageId,
                ThreadId = draft.ThreadId ?? existing.ThreadId,
            };
        }

        stored = stored with { AccountId = AccountId, IsDiscarded = false, SyncState = DraftSyncState.Dirty, UpdatedAt = Clock.Now() };
        await Store.SaveDraftAsync(stored, cancellationToken).ConfigureAwait(false);
        Wake();
    }

    /// <summary>Discards a draft: gone from the list now, deleted on Gmail by the next pass.</summary>
    public async Task DiscardDraftAsync(string id, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(id);
        if (await Store.GetDraftAsync(AccountId, id, cancellationToken).ConfigureAwait(false) is not { } draft)
        {
            return;
        }

        if (draft.RemoteId is null)
        {
            await Store.DeleteDraftAsync(AccountId, id, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await Store.SaveDraftAsync(
                draft with { IsDiscarded = true, SyncState = DraftSyncState.Dirty, UpdatedAt = Clock.Now() },
                cancellationToken).ConfigureAwait(false);
            Wake();
        }
    }

    // MARK: Upload

    /// <summary>APPEND (and delete the previous copy) for edited drafts, delete for discarded ones.</summary>
    internal async Task PushDraftsAsync(CancellationToken cancellationToken)
    {
        if (await Store.GetAccountAsync(AccountId, cancellationToken).ConfigureAwait(false) is not { } account)
        {
            return;
        }

        foreach (var draft in await Store.GetDraftsNeedingSyncAsync(AccountId, cancellationToken).ConfigureAwait(false))
        {
            try
            {
                await PushAsync(draft, account, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error) when (error is not OperationCanceledException)
            {
                if (SyncFailure.From(error) is SyncFailure.LoginExpired or SyncFailure.Offline)
                {
                    throw;
                }
            }
        }
    }

    private async Task PushAsync(Draft draft, Account account, CancellationToken cancellationToken)
    {
        if (draft.IsDiscarded)
        {
            if (draft.RemoteId is { } remote)
            {
                await DeleteRemoteDraftAsync(remote, cancellationToken).ConfigureAwait(false);
            }

            await Store.DeleteDraftAsync(AccountId, draft.Id, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (HasNoUserText(draft))
        {
            await DropEmptyDraftAsync(draft, cancellationToken).ConfigureAwait(false);
            return;
        }

        var raw = await MimeForAsync(draft, account, cancellationToken).ConfigureAwait(false);
        var appended = await Server.AppendAsync(
            Names.Drafts, raw, ["\\Draft", "\\Seen"], Clock.Now(), cancellationToken).ConfigureAwait(false);
        (string Message, string Thread)? ids = null;
        if (appended.Uid is { } uid)
        {
            var fetched = await Server.FetchHeadersAsync(Names.Drafts, [new ImapUidRange(uid, uid)], cancellationToken).ConfigureAwait(false);
            if (fetched.Count > 0 && fetched[0].GmMsgIdHex is { } messageId && fetched[0].GmThreadIdHex is { } threadId)
            {
                ids = (messageId, threadId);
            }
        }

        // The previous copy goes only after the new one is in: a failure never leaves the draft without a server copy.
        if (draft.RemoteId is not null && draft.RemoteId != ids?.Message)
        {
            await DeleteRemoteDraftAsync(draft.RemoteId, cancellationToken).ConfigureAwait(false);
        }

        // Edited again while uploading: stay dirty so the newer text goes up next time.
        if (await Store.GetDraftAsync(AccountId, draft.Id, cancellationToken).ConfigureAwait(false) is not { } current)
        {
            return;
        }

        current = current with
        {
            RemoteId = ids?.Message ?? current.RemoteId,
            MessageId = ids?.Message ?? current.MessageId,
            ThreadId = ids?.Thread ?? current.ThreadId,
        };
        if (current.UpdatedAt == draft.UpdatedAt)
        {
            current = current with { SyncState = DraftSyncState.Synced };
        }

        await Store.SaveDraftAsync(current, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Deletes the server copy of a draft (its Gmail message id is the draft's remote id).</summary>
    private async Task DeleteRemoteDraftAsync(string remoteId, CancellationToken cancellationToken)
    {
        if (HeaderMapping.DecimalId(remoteId) is not { } decimalId)
        {
            return;
        }

        var uids = await Server.SearchMessageIdAsync(Names.Drafts, decimalId, cancellationToken).ConfigureAwait(false);
        await Server.DeleteMessagesAsync(Names.Drafts, uids, cancellationToken).ConfigureAwait(false);
    }
    /// <summary>A draft with nothing the user wrote: only the quoted original of a reply or forward, or no text, subject or recipient at all.</summary>
    internal static bool HasNoUserText(Draft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var (text, hasQuote) = QuoteDetector.DraftText(draft.BodyHtml);
        if (text.Length > 0)
        {
            return false;
        }

        var hasHeaders = draft.Subject.Length > 0 || draft.To.Count > 0 || draft.Cc.Count > 0 || draft.Bcc.Count > 0;
        return hasQuote || !hasHeaders;
    }

    /// <summary>
    /// An empty draft never reaches Gmail (a reply started and abandoned would leave a "You" message with only the quote in the thread).
    /// One that was saved while it still had text is deleted there, and the local row goes: typing again saves it afresh.
    /// </summary>
    private async Task DropEmptyDraftAsync(Draft draft, CancellationToken cancellationToken)
    {
        if (draft.RemoteId is { } remote)
        {
            await DeleteRemoteDraftAsync(remote, cancellationToken).ConfigureAwait(false);
            await RemoveDraftMessageAsync(draft, cancellationToken).ConfigureAwait(false);
        }

        await Store.DeleteDraftAsync(AccountId, draft.Id, cancellationToken).ConfigureAwait(false);
    }

    private async Task RemoveDraftMessageAsync(Draft draft, CancellationToken cancellationToken)
    {
        if (draft.MessageId is not { } messageId)
        {
            return;
        }

        await Store.DeleteMessagesAsync(AccountId, [messageId], cancellationToken).ConfigureAwait(false);
        if (draft.ThreadId is { } thread)
        {
            Emit(new SyncEventKind.ThreadsChanged([thread]));
        }
    }

    private async Task<byte[]> MimeForAsync(Draft draft, Account account, CancellationToken cancellationToken)
    {
        var message = new OutgoingMessage(new Mailbox(account.Name, account.Email))
        {
            To = [.. draft.To.Select(ToMailbox)],
            Cc = [.. draft.Cc.Select(ToMailbox)],
            Bcc = [.. draft.Bcc.Select(ToMailbox)],
            Subject = draft.Subject,
            Html = draft.BodyHtml,
        };
        var raw = MessageBuilder.Build(message).Raw;

        // A scheduled draft keeps its time in the Gmail copy, so another PC (or a reinstall) can see the schedule.
        var scheduled = (await Store.GetScheduledSendsAsync(AccountId, cancellationToken).ConfigureAwait(false)).FirstOrDefault(entry => entry.DraftId == draft.Id);
        if (scheduled is not null)
        {
            raw = MessageHeaderEditor.Setting(raw, MessageHeaderEditor.SendAtHeader, scheduled.SendAt.ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        return raw;
    }

    private static Mailbox ToMailbox(EmailAddress address) => address.Name is { } name ? new Mailbox(name, address.Email) : new Mailbox(address.Email);

    // MARK: Download

    /// <summary>Brings in drafts made elsewhere and forgets synced drafts that no longer exist on Gmail (sent or deleted on another device).</summary>
    internal async Task PullDraftsAsync(CancellationToken cancellationToken)
    {
        var remote = new Dictionary<string, uint>(StringComparer.Ordinal);
        foreach (var item in await Server.FetchIdentitiesAsync(Names.Drafts, cancellationToken).ConfigureAwait(false))
        {
            if (item.GmMsgIdHex is { } id && item.Uid is { } uid)
            {
                remote[id] = uid;
            }
        }

        var local = await Store.GetDraftsAsync(AccountId, cancellationToken).ConfigureAwait(false);
        var known = local.Select(draft => draft.RemoteId).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var fresh = remote.Where(pair => !known.Contains(pair.Key)).ToList();
        if (fresh.Count > 0)
        {
            var bodies = await Server.FetchMessagesAsync(Names.Drafts, [.. fresh.Select(pair => pair.Value)], prefix: null, cancellationToken).ConfigureAwait(false);
            foreach (var (id, uid) in fresh.Select(pair => (pair.Key, pair.Value)).OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                if (bodies.TryGetValue(uid, out var data) && DraftFrom(data, id, AccountId, Clock.Now()) is { } draft)
                {
                    await Store.SaveDraftAsync(draft, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        foreach (var draft in local.Where(draft => draft.SyncState == DraftSyncState.Synced))
        {
            if (draft.RemoteId is { } id && !remote.ContainsKey(id))
            {
                await Store.DeleteDraftAsync(AccountId, draft.Id, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static Draft? DraftFrom(byte[] raw, string messageId, AccountId accountId, DateTimeOffset now)
    {
        MessageContent content;
        try
        {
            content = MessageReader.ParseRaw(raw);
        }
        catch (MimeException)
        {
            return null;
        }

        static ValueList<EmailAddress> Addresses(IEnumerable<Mailbox> list) => list.Select(item => new EmailAddress(item.Address, item.Name)).ToValueList();
        var html = content.Html ?? (content.Text is { } text ? HtmlText.PlainTextToHtml(text) : string.Empty);
        return new Draft(
            accountId,
            remoteId: messageId,
            messageId: messageId,
            subject: content.Subject,
            to: Addresses(content.Headers.To),
            cc: Addresses(content.Headers.Cc),
            bcc: Addresses(content.Headers.Bcc),
            bodyHtml: html,
            syncState: DraftSyncState.Synced,
            updatedAt: now);
    }
}
