using GNative.Core.Gmail;
using GNative.Core.Mail;
using GNative.Core.Mime;
using GNative.Core.Model;
using GNative.Core.Store;

namespace GNative.Desktop.Services;

/// <summary>
/// What the reader and the composer need from the store and Gmail, behind the account boundary: every call names its account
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
            return MessageReader.ParseFull(data);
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

    /// <summary>The bytes of an inline (cid:) image of a message: embedded in the message, or fetched like an attachment. Null when it cannot be had.</summary>
    public async Task<byte[]?> InlineImageDataAsync(AccountId account, string messageId, InlineImage image, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (image.Data.EmbeddedBytes is { } embedded)
        {
            return embedded;
        }

        if (image.Data.RemoteAttachmentId is not { } attachmentId)
        {
            return null;
        }

        try
        {
            return await AttachmentDataAsync(account, messageId, image.PartId, attachmentId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error) when (error is GmailException or AppServicesException or HttpRequestException or IOException)
        {
            return null;
        }
    }

    /// <summary>An attachment's bytes: the cached copy, or <c>attachments.get</c> (then cached).</summary>
    public async Task<byte[]> AttachmentDataAsync(AccountId account, string messageId, string partId, string attachmentId, CancellationToken cancellationToken = default)
    {
        if (await BestEffort(() => _store.GetAttachmentDataAsync(account, messageId, partId, cancellationToken)).ConfigureAwait(false) is { } cached)
        {
            return cached;
        }

        var client = ClientOf(account) ?? throw new AppServicesException(AppServicesErrorKind.UnknownAccount);
        var body = await client.GetAttachmentAsync(messageId, attachmentId, cancellationToken).ConfigureAwait(false);
        var bytes = body.DecodedData ?? [];
        _ = await BestEffort(async () =>
        {
            await _store.StoreAttachmentDataAsync(account, messageId, partId, bytes, cancellationToken).ConfigureAwait(false);
            return true;
        }).ConfigureAwait(false);
        return bytes;
    }

    /// <summary>The message as Gmail sent it (RFC 822 source, <c>format=raw</c>): for "Raw Source" and "Forward as Attachment".</summary>
    public async Task<byte[]> RawMessageAsync(AccountId account, string messageId, CancellationToken cancellationToken = default)
    {
        var client = ClientOf(account) ?? throw new AppServicesException(AppServicesErrorKind.UnknownAccount);
        var message = await client.GetMessageAsync(messageId, MessageFormat.Raw, cancellationToken).ConfigureAwait(false);
        return message.RawData ?? throw new AppServicesException(AppServicesErrorKind.UnknownAccount);
    }

    /// <summary>
    /// The addresses the account can send from: its own address first, then Gmail's <c>sendAs</c> aliases. A failure (offline) leaves just
    /// the account address, so composing never waits for the network.
    /// </summary>
    public async Task<IReadOnlyList<SenderAddress>> SenderAddressesAsync(AccountId id, CancellationToken cancellationToken = default)
    {
        if (Account(id) is not { } account)
        {
            return [];
        }

        var result = new List<SenderAddress> { new(account.Email, null, false) };
        if (ClientOf(id) is { } client && await BestEffort(() => client.ListSendAsAsync(cancellationToken)).ConfigureAwait(false) is { } aliases)
        {
            foreach (var alias in aliases)
            {
                if (!string.Equals(alias.SendAsEmail, account.Email, StringComparison.OrdinalIgnoreCase) && alias.VerificationStatus != "pending")
                {
                    result.Add(new SenderAddress(alias.SendAsEmail, alias.DisplayName, true));
                }
            }
        }

        return result;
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
