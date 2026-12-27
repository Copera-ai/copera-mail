using GNative.Core.Imap;
using GNative.Core.Mime;
using GNative.Core.Model;

namespace GNative.Core.Sync;

public sealed partial class AccountSync
{
    private sealed record SentRef(string Id, string? ThreadId);

    // MARK: Queueing

    /// <summary>
    /// Queues a message behind an undo window (<paramref name="undoDelay"/>, 5 s by default). It goes out by itself, also after a
    /// restart and after the PC comes back online.
    /// </summary>
    public Task<OutboxSend> SendAsync(
        OutgoingMessage message,
        string? draftId = null,
        string? threadId = null,
        TimeSpan? undoDelay = null,
        CancellationToken cancellationToken = default)
    {
        var delay = undoDelay ?? TimeSpan.FromSeconds(5);
        return EnqueueAsync(message, draftId, threadId, Clock.Now() + (delay > TimeSpan.Zero ? delay : TimeSpan.Zero), scheduled: false, cancellationToken);
    }

    /// <summary>Queues a message for <paramref name="at"/>. The <c>X-Copera-Mail-Send-At</c> header marks it, and the schedule row survives restarts.</summary>
    public Task<OutboxSend> ScheduleAsync(
        OutgoingMessage message,
        string draftId,
        DateTimeOffset at,
        string? threadId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draftId);
        if (at <= Clock.Now())
        {
            throw SyncException.Invalid("the schedule time has passed");
        }

        return EnqueueAsync(message, draftId, threadId, at, scheduled: true, cancellationToken);
    }

    private async Task<OutboxSend> EnqueueAsync(
        OutgoingMessage message,
        string? draftId,
        string? threadId,
        DateTimeOffset sendAt,
        bool scheduled,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        BuiltMessage built;
        try
        {
            built = MessageBuilder.Build(message);
        }
        catch (MimeException)
        {
            throw SyncException.Invalid("the message cannot be built");
        }

        var token = "gn-" + Guid.NewGuid().ToString("D").ToLowerInvariant();
        var mime = MessageHeaderEditor.Setting(built.Raw, MessageHeaderEditor.SendIdHeader, token);
        var draft = draftId ?? "send-" + token;
        if (scheduled)
        {
            mime = MessageHeaderEditor.Setting(mime, MessageHeaderEditor.SendAtHeader, sendAt.ToUnixTimeMilliseconds().ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        var now = Clock.Now();
        var queued = await Store.EnqueueAsync(
            new OutboxSend(AccountId, draft, built.MessageId, token, mime, sendAt, threadId: threadId, createdAt: now, updatedAt: now),
            cancellationToken).ConfigureAwait(false);
        if (scheduled)
        {
            await Store.ScheduleAsync(new ScheduledSend(AccountId, draft, sendAt, Clock.Now()), cancellationToken).ConfigureAwait(false);
            await Store.LinkScheduledAsync(AccountId, draft, queued.Id, isLate: false, cancellationToken).ConfigureAwait(false);
        }

        EmitSend(queued, new SendPhase.Pending(sendAt));
        Wake();
        return queued;
    }

    /// <summary>Undo send: only works inside the window. Returns whether the send was cancelled.</summary>
    public async Task<bool> CancelSendAsync(long id, CancellationToken cancellationToken = default)
    {
        if (await Store.GetSendAsync(id, cancellationToken).ConfigureAwait(false) is not { } queued
            || !await Store.CancelSendAsync(id, Clock.Now(), cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        await Store.RemoveScheduledAsync(AccountId, queued.DraftId, cancellationToken).ConfigureAwait(false);
        EmitSend(queued, new SendPhase.Cancelled());
        return true;
    }

    /// <summary>Skips the rest of the window, or reopens a failed send.</summary>
    public async Task SendNowAsync(long id, CancellationToken cancellationToken = default)
    {
        if (await Store.GetSendAsync(id, cancellationToken).ConfigureAwait(false) is not { } queued || queued.AccountId != AccountId)
        {
            return;
        }

        if (queued.State is OutboxState.Failed or OutboxState.Pending)
        {
            var now = Clock.Now();
            await Store.RequeueSendAsync(id, now, error: null, queued.IsUncertain, refundAttempt: false, now, cancellationToken).ConfigureAwait(false);
            Wake();
        }
    }

    private void EmitSend(OutboxSend send, SendPhase phase) => Emit(new SyncEventKind.Send(new SendUpdate(send.Id, send.DraftId, phase)));

    // MARK: Delivery

    /// <summary>Sends what is due. An unfinished earlier attempt is looked up in Sent first, so a lost answer never sends twice.</summary>
    internal async Task ProcessDueSendsAsync(CancellationToken cancellationToken)
    {
        if (await BestEffort.TryAsync(() => Store.GetDueSendsAsync(Clock.Now(), cancellationToken)).ConfigureAwait(false) is not { } all)
        {
            return;
        }

        foreach (var item in all.Where(send => send.AccountId == AccountId))
        {
            cancellationToken.ThrowIfCancellationRequested();
            await DeliverAsync(item, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task DeliverAsync(OutboxSend item, CancellationToken cancellationToken)
    {
        try
        {
            await Store.BeginAttemptAsync(item.Id, Clock.Now(), cancellationToken).ConfigureAwait(false);
            EmitSend(item, new SendPhase.Sending());
            if (item.IsUncertain && await FindSentAsync(item, cancellationToken).ConfigureAwait(false) is { } found)
            {
                await FinishSentAsync(item, found.Id, found.ThreadId ?? item.ThreadId ?? found.Id, cancellationToken).ConfigureAwait(false);
                return;
            }

            if (await Store.GetAccountAsync(AccountId, cancellationToken).ConfigureAwait(false) is not { } account)
            {
                throw SyncException.AccountNotFound();
            }

            var mime = item.Mime.ToArray();

            // Gmail files the copy in Sent by itself. Bcc stays in the envelope, never in the message the recipients get.
            await Submitter.SendAsync(account.Email, Recipients(mime), MessageHeaderEditor.Removing(mime, "Bcc"), cancellationToken).ConfigureAwait(false);
            var sent = await WaitForSentAsync(item, cancellationToken).ConfigureAwait(false);
            await FinishSentAsync(
                item,
                sent?.Id ?? item.MessageIdHeader,
                sent?.ThreadId ?? item.ThreadId ?? item.MessageIdHeader,
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // A cancellation (the engine stopping) leaves the row in "sending": the next launch marks it uncertain and looks in Sent first.
            await HandleSendFailureAsync(error, item, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task HandleSendFailureAsync(Exception error, OutboxSend item, CancellationToken cancellationToken)
    {
        var failure = SyncFailure.From(error);
        var attempts = item.Attempts + 1;
        var now = Clock.Now();
        try
        {
            switch (failure)
            {
                case SyncFailure.Offline:
                    {
                        // The message waits in the queue and goes out on reconnect.
                        var retry = now + Config.SendBackoff;
                        await Store.RequeueSendAsync(item.Id, retry, error: null, item.IsUncertain, refundAttempt: true, now, cancellationToken).ConfigureAwait(false);
                        EmitSend(item, new SendPhase.Waiting(retry));
                        SetStatus(new AccountSyncStatus.Offline(LastSync));
                        break;
                    }

                case SyncFailure.RateLimited:
                    {
                        var retry = now + Config.SendBackoff;
                        await Store.RequeueSendAsync(item.Id, retry, failure.Message, item.IsUncertain, refundAttempt: true, now, cancellationToken).ConfigureAwait(false);
                        EmitSend(item, new SendPhase.Waiting(retry));
                        break;
                    }

                case SyncFailure.Transient when attempts < Config.MaxSendAttempts:
                    {
                        // The request may have reached the server: the next attempt checks Sent first.
                        var retry = now + Backoff(Config.SendBackoff, TimeSpan.FromSeconds(300), attempts);
                        await Store.RequeueSendAsync(item.Id, retry, failure.Message, uncertain: true, refundAttempt: false, now, cancellationToken).ConfigureAwait(false);
                        EmitSend(item, new SendPhase.Waiting(retry));
                        break;
                    }

                case SyncFailure.LoginExpired:
                    {
                        var retry = now + Config.SendBackoff;
                        await Store.RequeueSendAsync(item.Id, retry, error: null, item.IsUncertain, refundAttempt: true, now, cancellationToken).ConfigureAwait(false);
                        EmitSend(item, new SendPhase.Failed(failure.Message, Retryable: true));
                        SetStatus(new AccountSyncStatus.LoginExpired());
                        break;
                    }

                case SyncFailure.Transient:
                    await Store.MarkSendFailedAsync(item.Id, failure.Message, uncertain: true, now, cancellationToken).ConfigureAwait(false);
                    EmitSend(item, new SendPhase.Failed(failure.Message, Retryable: true));
                    break;
                default:
                    await Store.MarkSendFailedAsync(item.Id, failure.Message, uncertain: false, now, cancellationToken).ConfigureAwait(false);
                    EmitSend(item, new SendPhase.Failed(failure.Message, Retryable: false));
                    break;
            }
        }
        catch (Exception storeError) when (storeError is not OperationCanceledException)
        {
            Log("send queue update failed: " + SyncFailure.LogText(storeError));
            EmitSend(item, new SendPhase.Failed("the send queue could not be updated", Retryable: true));
        }
    }

    private async Task FinishSentAsync(OutboxSend item, string messageId, string threadId, CancellationToken cancellationToken)
    {
        await Store.MarkSentAsync(item.Id, messageId, threadId, Clock.Now(), cancellationToken).ConfigureAwait(false);
        var scheduled = (await Store.GetScheduledSendsAsync(AccountId, cancellationToken).ConfigureAwait(false)).FirstOrDefault(entry => entry.DraftId == item.DraftId);
        var late = scheduled is not null && Clock.Now() - scheduled.SendAt > Config.LateSendThreshold;
        if (scheduled is not null)
        {
            await Store.RemoveScheduledAsync(AccountId, item.DraftId, cancellationToken).ConfigureAwait(false);
        }

        await DropDraftAsync(item.DraftId, cancellationToken).ConfigureAwait(false);
        var mime = item.Mime.ToArray();
        var recipients = new List<EmailAddress>();
        foreach (var header in new[] { "To", "Cc", "Bcc" })
        {
            if (MessageHeaderEditor.Value(mime, header) is { } value)
            {
                recipients.AddRange(Mailbox.ParseList(value).Select(mailbox => new EmailAddress(mailbox.Address, mailbox.Name)));
            }
        }

        await BestEffort.TryAsync(() => Store.RecordSentRecipientsAsync(AccountId, recipients, Clock.Now(), cancellationToken)).ConfigureAwait(false);
        EmitSend(item, new SendPhase.Sent(messageId, threadId, late));
        Emit(new SyncEventKind.ThreadsChanged([threadId]));
    }

    /// <summary>The draft a message was sent from goes away, here and (if it was uploaded) on Gmail.</summary>
    private async Task DropDraftAsync(string draftId, CancellationToken cancellationToken)
    {
        if (await BestEffort.TryAsync(() => Store.GetDraftAsync(AccountId, draftId, cancellationToken)).ConfigureAwait(false) is not { } draft)
        {
            return;
        }

        if (draft.RemoteId is { } remote)
        {
            await BestEffort.TryAsync(() => DeleteRemoteDraftAsync(remote, cancellationToken)).ConfigureAwait(false);
        }

        await BestEffort.TryAsync(() => Store.DeleteDraftAsync(AccountId, draftId, cancellationToken)).ConfigureAwait(false);
    }

    // MARK: Looking in Sent

    /// <summary>
    /// The Sent copy Gmail made of a message: Gmail files it a moment after SMTP accepts it, so the search is repeated a few times.
    /// Whatever is found is stored at once, so the conversation shows the sent message without waiting for a cycle.
    /// </summary>
    private async Task<SentRef?> WaitForSentAsync(OutboxSend item, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 4; attempt++)
        {
            if (attempt > 0)
            {
                await Clock.SleepAsync(TimeSpan.FromSeconds(1.5), cancellationToken).ConfigureAwait(false);
            }

            if (await BestEffort.TryAsync(() => FindSentAsync(item, cancellationToken)).ConfigureAwait(false) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    /// <summary>Finds an earlier attempt of this send in All Mail by its Message-ID header (<c>rfc822msgid:</c>); stores it when found.</summary>
    private async Task<SentRef?> FindSentAsync(OutboxSend item, CancellationToken cancellationToken)
    {
        var uids = await Server.SearchRawAsync(Names.AllMail, "rfc822msgid:" + item.MessageIdHeader, cancellationToken).ConfigureAwait(false);
        if (uids.Count == 0)
        {
            return null;
        }

        var uid = uids[^1];
        var data = await Server.FetchHeadersAsync(Names.AllMail, [new ImapUidRange(uid, uid)], cancellationToken).ConfigureAwait(false);
        if (data.Select(item => HeaderMapping.Record(item, inAllMail: true)).OfType<Store.MessageHeaderRecord>().FirstOrDefault() is not { } record)
        {
            return null;
        }

        await Store.UpsertHeadersAsync(AccountId, [record], cancellationToken).ConfigureAwait(false);
        return new SentRef(record.MessageId, record.ThreadId);
    }

    private static readonly string[] AddressHeaders = ["To", "Cc", "Bcc"];

    /// <summary>Every To, Cc and Bcc address of a message, for the SMTP envelope.</summary>
    internal static IReadOnlyList<string> Recipients(byte[] mime) =>
        [.. AddressHeaders
            .Select(header => MessageHeaderEditor.Value(mime, header))
            .OfType<string>()
            .SelectMany(Mailbox.ParseList)
            .Select(mailbox => mailbox.Address)];
}
