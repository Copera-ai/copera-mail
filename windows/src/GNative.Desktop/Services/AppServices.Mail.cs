using GNative.Core.Mail;
using GNative.Core.Mime;
using GNative.Core.Model;
using GNative.Core.Store;

namespace GNative.Desktop.Services;

/// <summary>
/// What the reader and the composer need from the store and the account's server, behind the account boundary: every call names its account
/// (AppServices+Mail.swift, +Sending.swift).
/// </summary>
public sealed partial class AppServices
{
    /// <summary>The parsed message (body, inline images, attachments) from the copy the sync stored. Null when it was never downloaded.</summary>
    public async Task<MessageContent?> MessageContentAsync(AccountId account, string messageId, CancellationToken cancellationToken = default)
    {
        var data = await BestEffort(() => _store.GetBodyAsync(account, messageId, BodyFormat.Full, cancellationToken)).ConfigureAwait(false);
        if (data is null)
        {
            return null;
        }

        try
        {
            return MessageReader.ParseRaw(data);
        }
        catch (MimeException)
        {
            return null;
        }
    }

    /// <summary>Downloads the bodies of a conversation that the lists showed by headers and snippet only. A failure (offline) leaves the snippets.</summary>
    public async Task EnsureFullThreadAsync(AccountId account, string threadId, CancellationToken cancellationToken = default)
    {
        if (Sync(account) is { } sync)
        {
            _ = await BestEffort(async () =>
            {
                await sync.LoadFullThreadAsync(threadId, cancellationToken).ConfigureAwait(false);
                return true;
            }).ConfigureAwait(false);
        }
    }

    /// <summary>An attachment's bytes from what is already stored (the cached copy, or cut out of the stored message), never from the network. Null when not local.</summary>
    public async Task<byte[]?> LocalAttachmentDataAsync(AccountId account, string messageId, string partId, CancellationToken cancellationToken = default)
    {
        if (await BestEffort(() => _store.GetAttachmentDataAsync(account, messageId, partId, cancellationToken)).ConfigureAwait(false) is { } cached)
        {
            return cached;
        }

        if (await BestEffort(() => _store.GetBodyAsync(account, messageId, BodyFormat.Full, cancellationToken)).ConfigureAwait(false) is not { } raw)
        {
            return null;
        }

        try
        {
            return MessageReader.ExtractPart(raw, partId);
        }
        catch (MimeException)
        {
            return null;
        }
    }

    /// <summary>The bytes of an inline (cid:) image of a message: they travel inside the message.</summary>
    public static Task<byte[]?> InlineImageDataAsync(InlineImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        return Task.FromResult<byte[]?>(image.Data);
    }

    /// <summary>An attachment's bytes: the cached copy, or cut out of the message (downloaded first when needed) and cached.</summary>
    public async Task<byte[]> AttachmentDataAsync(AccountId account, string messageId, string partId, CancellationToken cancellationToken = default)
    {
        var sync = Sync(account) ?? throw new AppServicesException(AppServicesErrorKind.UnknownAccount);
        return await sync.AttachmentBytesAsync(messageId, partId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The message as Gmail holds it (RFC 822 source): for "Show Original" and "Forward as Attachment".</summary>
    public async Task<byte[]> RawMessageAsync(AccountId account, string messageId, CancellationToken cancellationToken = default)
    {
        var sync = Sync(account) ?? throw new AppServicesException(AppServicesErrorKind.UnknownAccount);
        return await sync.RawMessageAsync(messageId, cancellationToken).ConfigureAwait(false);
    }

    // Sending

    /// <summary>Queues the message behind the undo window (or for a date). Offline, it waits in the queue and goes out when the network is back.</summary>
    public async Task<OutboxSend> QueueSendAsync(
        OutgoingMessage message,
        AccountId account,
        TimeSpan undoDelay,
        DateTimeOffset? scheduledAt = null,
        string? draftId = null,
        string? threadId = null,
        CancellationToken cancellationToken = default)
    {
        var sync = Sync(account) ?? throw new AppServicesException(AppServicesErrorKind.UnknownAccount);
        message = message with { From = await AllowedSenderAsync(message.From, account, cancellationToken).ConfigureAwait(false) };
        return scheduledAt is { } at && draftId is not null
            ? await sync.ScheduleAsync(message, draftId, at, threadId, cancellationToken).ConfigureAwait(false)
            : await sync.SendAsync(message, draftId, threadId, undoDelay, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Undo send. False when the window is over.</summary>
    public Task<bool> CancelSendAsync(AccountId account, long id, CancellationToken cancellationToken = default) =>
        (Sync(account) ?? throw new AppServicesException(AppServicesErrorKind.UnknownAccount)).CancelSendAsync(id, cancellationToken);

    /// <summary>"Retry" on a failed send, or skipping the rest of the undo window.</summary>
    public Task SendNowAsync(AccountId account, long id, CancellationToken cancellationToken = default) =>
        (Sync(account) ?? throw new AppServicesException(AppServicesErrorKind.UnknownAccount)).SendNowAsync(id, cancellationToken);

    /// <summary>Autosave of what is being written: it shows in Drafts and goes up to Gmail.</summary>
    /// <summary>
    /// Autosave. An account with no running sync (no saved password, or one that needs a new app password) keeps the draft in the store;
    /// it goes up to Gmail when the account syncs again.
    /// </summary>
    public async Task SaveDraftAsync(Draft draft, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (Sync(draft.AccountId) is { } sync)
        {
            await sync.SaveDraftAsync(draft, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (Account(draft.AccountId) is null)
        {
            throw new AppServicesException(AppServicesErrorKind.UnknownAccount);
        }

        var existing = await _store.GetDraftAsync(draft.AccountId, draft.Id, cancellationToken).ConfigureAwait(false);
        var stored = existing is null
            ? draft
            : draft with { RemoteId = draft.RemoteId ?? existing.RemoteId, MessageId = draft.MessageId ?? existing.MessageId, ThreadId = draft.ThreadId ?? existing.ThreadId };
        await _store.SaveDraftAsync(
            stored with { IsDiscarded = false, SyncState = DraftSyncState.Dirty, UpdatedAt = _configuration.Clock.Now() },
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Discards a draft. Without a running sync the local copy is removed and nothing is thrown (the Gmail copy, if any, stays).</summary>
    public async Task DiscardDraftAsync(AccountId account, string id, CancellationToken cancellationToken = default)
    {
        if (Sync(account) is { } sync)
        {
            await sync.DiscardDraftAsync(id, cancellationToken).ConfigureAwait(false);
            return;
        }

        await _store.DeleteDraftAsync(account, id, cancellationToken).ConfigureAwait(false);
    }
}
