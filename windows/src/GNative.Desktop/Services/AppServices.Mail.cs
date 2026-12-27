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

    /// <summary>The message as Gmail holds it (RFC 822 source): for "Raw Source" and "Forward as Attachment".</summary>
    public async Task<byte[]> RawMessageAsync(AccountId account, string messageId, CancellationToken cancellationToken = default)
    {
        var sync = Sync(account) ?? throw new AppServicesException(AppServicesErrorKind.UnknownAccount);
        return await sync.RawMessageAsync(messageId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The addresses the account can send from: its own address. Gmail's IMAP cannot list the "Send mail as" addresses, so there are no others
    /// yet (the Mac keeps the ones the user types in; the Windows store does not have that table yet).
    /// </summary>
    public Task<IReadOnlyList<SenderAddress>> SenderAddressesAsync(AccountId id, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<SenderAddress>>(Account(id) is { } account ? [new SenderAddress(account.Email, null, false)] : []);
    }

    // Sending

    /// <summary>Queues the message behind the undo window (or for a date). Offline, it waits in the queue and goes out when the network is back.</summary>
    public Task<OutboxSend> QueueSendAsync(
        OutgoingMessage message,
        AccountId account,
        TimeSpan undoDelay,
        DateTimeOffset? scheduledAt = null,
        string? draftId = null,
        string? threadId = null,
        CancellationToken cancellationToken = default)
    {
        var sync = Sync(account) ?? throw new AppServicesException(AppServicesErrorKind.UnknownAccount);
        return scheduledAt is { } at && draftId is not null
            ? sync.ScheduleAsync(message, draftId, at, threadId, cancellationToken)
            : sync.SendAsync(message, draftId, threadId, undoDelay, cancellationToken);
    }

    /// <summary>Undo send. False when the window is over.</summary>
    public Task<bool> CancelSendAsync(AccountId account, long id, CancellationToken cancellationToken = default) =>
        (Sync(account) ?? throw new AppServicesException(AppServicesErrorKind.UnknownAccount)).CancelSendAsync(id, cancellationToken);

    /// <summary>"Retry" on a failed send, or skipping the rest of the undo window.</summary>
    public Task SendNowAsync(AccountId account, long id, CancellationToken cancellationToken = default) =>
        (Sync(account) ?? throw new AppServicesException(AppServicesErrorKind.UnknownAccount)).SendNowAsync(id, cancellationToken);

    /// <summary>Autosave of what is being written: it shows in Drafts and goes up to Gmail.</summary>
    public Task SaveDraftAsync(Draft draft, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        return (Sync(draft.AccountId) ?? throw new AppServicesException(AppServicesErrorKind.UnknownAccount)).SaveDraftAsync(draft, cancellationToken);
    }

    public Task DiscardDraftAsync(AccountId account, string id, CancellationToken cancellationToken = default) =>
        (Sync(account) ?? throw new AppServicesException(AppServicesErrorKind.UnknownAccount)).DiscardDraftAsync(id, cancellationToken);
}
