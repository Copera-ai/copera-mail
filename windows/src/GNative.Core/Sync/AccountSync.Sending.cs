using GNative.Core.Gmail;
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

    /// <summary>Queues a message for <paramref name="at"/>. The <c>X-Gnative-Send-At</c> header marks it, and the schedule row survives restarts.</summary>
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

            var sent = await Client.SendMessageAsync(item.Mime.ToArray(), item.ThreadId, cancellationToken).ConfigureAwait(false);
            await FinishSentAsync(item, sent.Id, sent.ThreadId ?? item.ThreadId ?? sent.Id, cancellationToken).ConfigureAwait(false);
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

                case SyncFailure.RateLimited limited:
                    {
                        var wait = TimeSpan.FromSeconds(limited.RetryAfter ?? 0);
                        var retry = now + (wait > Config.SendBackoff ? wait : Config.SendBackoff);
                        await Store.RequeueSendAsync(item.Id, retry, failure.Message, item.IsUncertain, refundAttempt: true, now, cancellationToken).ConfigureAwait(false);
                        EmitSend(item, new SendPhase.Waiting(retry));
                        break;
                    }

                case SyncFailure.Transient when attempts < Config.MaxSendAttempts:
                    {
                        // The request may have reached Gmail: the next attempt checks Sent first.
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

        // The sent message enters the store (Sent, and its thread); a failure here is repaired by the next history pass.
        await BestEffort.TryAsync(() => DownloadAsync([threadId], forceFull: false, cancellationToken)).ConfigureAwait(false);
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
            await BestEffort.TryAsync(() => Client.DeleteDraftAsync(remote, cancellationToken)).ConfigureAwait(false);
        }

        await BestEffort.TryAsync(() => Store.DeleteDraftAsync(AccountId, draftId, cancellationToken)).ConfigureAwait(false);
    }

    // MARK: Looking in Sent

    /// <summary>
    /// Finds an earlier attempt of this send in Sent: by <c>rfc822msgid:</c>, then by the <c>X-Gnative-Send-Id</c> or Message-ID header of
    /// the messages sent since a minute before the first attempt, and last by equal subject and recipients (better not to duplicate).
    /// </summary>
    private async Task<SentRef?> FindSentAsync(OutboxSend item, CancellationToken cancellationToken)
    {
        var byId = await Client.ListMessagesAsync(
            new ListParams { Query = "rfc822msgid:" + item.MessageIdHeader, LabelIds = [SystemLabel.Sent], MaxResults = 1 },
            cancellationToken).ConfigureAwait(false);
        if (byId.Messages.Count > 0)
        {
            return new SentRef(byId.Messages[0].Id, byId.Messages[0].ThreadId);
        }

        var since = Math.Max((item.FirstAttemptAt ?? Clock.Now()).ToUnixTimeSeconds() - 60, 0);
        var list = await Client.ListMessagesAsync(
            new ListParams { Query = "in:sent after:" + since.ToString(System.Globalization.CultureInfo.InvariantCulture), MaxResults = 100 },
            cancellationToken).ConfigureAwait(false);
        if (list.Messages.Count == 0)
        {
            return null;
        }

        var candidates = await Client.BatchGetMessagesAsync([.. list.Messages.Select(message => message.Id)], MessageFormat.Metadata, cancellationToken).ConfigureAwait(false);
        var mime = item.Mime.ToArray();
        var subject = MessageHeaderEditor.Value(mime, "Subject") ?? string.Empty;
        var to = Addresses(MessageHeaderEditor.Value(mime, "To") ?? string.Empty);
        SentRef? fallback = null;
        foreach (var result in candidates.Where(result => result.IsSuccess))
        {
            var message = result.Value!;
            var reference = new SentRef(message.Id, message.ThreadId);
            var payload = message.Payload;
            if (payload?.Header(MessageHeaderEditor.SendIdHeader)?.Trim() == item.Token
                || payload?.Header("Message-ID")?.Trim('<', '>', ' ') == item.MessageIdHeader)
            {
                return reference;
            }

            if (fallback is null && payload?.Header("Subject") == subject && Addresses(payload?.Header("To") ?? string.Empty).SetEquals(to))
            {
                fallback = reference;
            }
        }

        return fallback;
    }

    private static HashSet<string> Addresses(string header) =>
        Mailbox.ParseList(header).Select(mailbox => mailbox.Address.ToLowerInvariant()).ToHashSet();
}
