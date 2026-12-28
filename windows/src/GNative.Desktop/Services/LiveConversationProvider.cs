using GNative.Core.Avatar;
using GNative.Core.Mail;
using GNative.Core.Mime;
using GNative.Core.Model;
using GNative.Core.Web;
using GNative.Desktop.Reader;

namespace GNative.Desktop.Services;

/// <summary>
/// Builds the reader's <see cref="ConversationContent"/> from the store: the sync keeps Gmail's full message, the MIME reader parses it,
/// and what the reader shows (quoted text, unsubscribe, sign-in code, attachments, avatars) is decided here, never in the view
/// (LiveConversationProvider.swift).
/// </summary>
public sealed class LiveConversationProvider : IConversationProvider, IConversationRefreshSource, IDisposable
{
    /// <summary>Inline images larger than this are not fetched for the page (they load when the user opens the attachment).</summary>
    public const int MaxInlineBytes = 4_000_000;

    /// <summary>Image attachments up to this size get a thumbnail.</summary>
    public const int MaxPreviewBytes = 2_500_000;

    private readonly AppServices _services;
    private readonly AvatarResolver? _avatars;
    private readonly object _lock = new();
    private CancellationTokenSource? _completion;
    private bool _disposed;

    public LiveConversationProvider(AppServices services, AvatarResolver? avatars = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
        _avatars = avatars;
    }

    /// <summary>Raised (on a background thread) when the download behind a conversation this provider returned has landed.</summary>
    public event Action<ConversationContent>? ContentRefreshed;

    /// <summary>
    /// Local first: what the store holds is returned at once, with no network wait. A message whose body is missing comes as a header with its
    /// snippet (<see cref="ConversationMessage.IsLoadingBody"/>); the bodies (and attachment previews) are downloaded in the background and
    /// arrive through <see cref="ContentRefreshed"/>.
    /// </summary>
    public async Task<ConversationContent> GetConversationAsync(ThreadKey key, CancellationToken cancellationToken)
    {
        var (content, incomplete) = await BuildContentAsync(key, network: false, cancellationToken).ConfigureAwait(false);
        if (incomplete)
        {
            StartCompletion(key);
        }
        else
        {
            CancelCompletion();
        }

        return content;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
        }

        CancelCompletion();
    }

    private void CancelCompletion()
    {
        CancellationTokenSource? previous;
        lock (_lock)
        {
            previous = _completion;
            _completion = null;
        }

        previous?.Cancel();
        previous?.Dispose();
    }

    private void StartCompletion(ThreadKey key)
    {
        CancellationTokenSource source;
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            var previous = _completion;
            source = new CancellationTokenSource();
            _completion = source;
            previous?.Cancel();
            previous?.Dispose();
        }

        // Tied to the shown conversation: opening another one cancels it. Failures leave the local content as it is.
        _ = Task.Run(() => CompleteAsync(key, source.Token), CancellationToken.None);
    }

    private async Task CompleteAsync(ThreadKey key, CancellationToken cancellationToken)
    {
        try
        {
            await _services.EnsureFullThreadAsync(key.Account, key.ThreadId, cancellationToken).ConfigureAwait(false);
            var (content, _) = await BuildContentAsync(key, network: true, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            ContentRefreshed?.Invoke(content);
        }
        catch (Exception error) when (error is OperationCanceledException or InvalidOperationException or AppServicesException or IOException
            or GNative.Core.Imap.ImapException or GNative.Core.Sync.SyncException)
        {
            // Cancelled, offline or gone: the reader keeps what it shows.
        }
    }

    private async Task<(ConversationContent Content, bool Incomplete)> BuildContentAsync(ThreadKey key, bool network, CancellationToken cancellationToken)
    {
        var store = _services.Store;
        var stored = await store.GetMessagesAsync(key.Account, key.ThreadId, cancellationToken).ConfigureAwait(false);
        if (stored.Count == 0 || _services.Account(key.Account) is not { } account)
        {
            throw new InvalidOperationException("The conversation is not in the store.");
        }

        var thread = await store.GetThreadAsync(key.Account, key.ThreadId, cancellationToken).ConfigureAwait(false);
        var labels = await store.GetLabelsAsync(key.Account, cancellationToken).ConfigureAwait(false);
        var snooze = await store.GetSnoozeAsync(key.Account, key.ThreadId, cancellationToken).ConfigureAwait(false);
        var me = account.Email.ToLowerInvariant();

        var messages = new List<ConversationMessage>(stored.Count);
        var progress = new Completeness();
        foreach (var message in stored)
        {
            messages.Add(await BuildAsync(message, account.Id, me, network, progress, cancellationToken).ConfigureAwait(false));
        }

        var labelIds = (thread?.LabelIds ?? [.. stored.SelectMany(message => message.LabelIds)]).ToHashSet(StringComparer.Ordinal);
        var chips = labels
            .Where(label => label.Kind == LabelKind.User && labelIds.Contains(label.Id))
            .Select(label => new ConversationChip(label.Id, label.Name, label.ColorBackground))
            .ToList();
        var built = new ConversationContent
        {
            Key = key,
            Subject = thread?.Subject ?? stored[^1].Subject,
            AccountName = account.Name,
            Mailbox = MailboxName(labelIds),
            LabelIds = labelIds,
            Labels = chips,
            Messages = messages,
            SnoozedUntil = snooze?.Until,
            MeName = account.Name,
            MeEmail = account.Email,
        };
        return (built, progress.Missing);
    }

    /// <summary>Whether something the reader shows is still to come (a body or a preview that is not local).</summary>
    private sealed class Completeness
    {
        public bool Missing { get; set; }
    }

    public static string MailboxName(IReadOnlySet<string> labels)
    {
        ArgumentNullException.ThrowIfNull(labels);
        return labels.Contains(SystemLabel.Trash) ? "Trash"
            : labels.Contains(SystemLabel.Spam) ? "Spam"
            : labels.Contains(SystemLabel.Inbox) ? "Inbox"
            : labels.Contains(SystemLabel.Draft) ? "Drafts"
            : labels.Contains(SystemLabel.Sent) ? "Sent"
            : "All Mail";
    }

    public static ConversationParticipant Participant(EmailAddress? address, string me) =>
        address is null
            ? new ConversationParticipant(string.Empty, string.Empty)
            : new ConversationParticipant(address.Name ?? string.Empty, address.Email, string.Equals(address.Email, me, StringComparison.OrdinalIgnoreCase));

    public static ConversationUnsubscribe? Map(GNative.Core.Mime.Unsubscribe value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return value.OneClick is { } oneClick ? new ConversationUnsubscribe.OneClick(oneClick)
            : value.Http is { } page ? new ConversationUnsubscribe.WebPage(page)
            : value.Mailto is { } mail ? new ConversationUnsubscribe.Mailto(mail.Address, mail.Subject)
            : null;
    }

    private async Task<ConversationMessage> BuildAsync(
        Message message, AccountId account, string me, bool network, Completeness progress, CancellationToken cancellationToken)
    {
        var content = await _services.MessageContentAsync(account, message.Id, cancellationToken).ConfigureAwait(false);
        var loading = content is null;
        if (loading)
        {
            progress.Missing = true;
        }

        var html = content?.Html;
        var plain = content?.PlainText ?? HtmlText.DecodeSnippet(message.Snippet);
        var htmlSplit = html is null ? null : QuoteDetector.SplitHtml(html);
        var textSplit = html is null && content?.Text is not null ? QuoteDetector.SplitText(plain) : null;
        var inline = await InlineResourcesAsync(content, html).ConfigureAwait(false);
        var attachments = await AttachmentListAsync(message, account, network, progress, cancellationToken).ConfigureAwait(false);
        var unsubscribe = content is null ? null : GNative.Core.Mime.Unsubscribe.Parse(content.Headers) is { } parsed ? Map(parsed) : null;
        var found = content?.LoginCode ?? LoginCodeDetector.Detect(message.Subject, plain, null, message.From?.Email);
        var isDraft = message.LabelIds.Contains(SystemLabel.Draft);
        // A draft shows only what the user wrote, never the quoted original; empty when there is none.
        var draftText = html is null ? textSplit?.Body.Trim() ?? string.Empty : QuoteDetector.DraftText(html).Text;
        return new ConversationMessage
        {
            Id = message.Id,
            Sender = Participant(message.From, me),
            To = [.. message.To.Select(address => Participant(address, me))],
            Cc = [.. message.Cc.Select(address => Participant(address, me))],
            Date = message.DateHeader ?? message.InternalDate,
            Html = htmlSplit?.Body,
            PlainText = textSplit?.Body ?? plain,
            Snippet = isDraft ? draftText : HtmlText.DecodeSnippet(message.Snippet),
            Attachments = attachments,
            Inline = inline,
            IsStarred = message.LabelIds.Contains(SystemLabel.Starred),
            IsUnread = message.IsUnread,
            IsDraft = isDraft,
            QuotedHtml = htmlSplit?.Quoted,
            QuotedText = textSplit?.Quoted,
            Unsubscribe = unsubscribe,
            LoginCode = found?.Code,
            LoginLink = found?.Link,
            AvatarPath = message.From is { } from ? _avatars?.Avatar(from.Email)?.FilePath : null,
            IsLoadingBody = loading && !isDraft,
        };
    }

    private static async Task<IReadOnlyDictionary<string, InlineResource>> InlineResourcesAsync(MessageContent? content, string? html)
    {
        var result = new Dictionary<string, InlineResource>(StringComparer.Ordinal);
        if (content is null || html is null || !html.Contains("cid:", StringComparison.OrdinalIgnoreCase))
        {
            return result;
        }

        foreach (var image in content.InlineImages.Where(image => image.Size <= MaxInlineBytes))
        {
            if (await AppServices.InlineImageDataAsync(image).ConfigureAwait(false) is { } data)
            {
                result[image.ContentId] = new InlineResource(data, image.ContentType);
            }
        }

        return result;
    }

    private async Task<IReadOnlyList<ConversationAttachment>> AttachmentListAsync(
        Message message, AccountId account, bool network, Completeness progress, CancellationToken cancellationToken)
    {
        var list = new List<ConversationAttachment>();
        foreach (var attachment in message.Attachments.Where(attachment => !attachment.IsInline && attachment.Filename.Length > 0))
        {
            ReadOnlyMemory<byte>? preview = null;
            if (attachment.MimeType.StartsWith("image/", StringComparison.Ordinal) && attachment.Size <= MaxPreviewBytes)
            {
                try
                {
                    // The first pass reads only what is stored; the background pass may download the message for the thumbnail.
                    preview = network
                        ? await _services.AttachmentDataAsync(account, message.Id, attachment.PartId, cancellationToken).ConfigureAwait(false)
                        : await _services.LocalAttachmentDataAsync(account, message.Id, attachment.PartId, cancellationToken).ConfigureAwait(false);
                    if (preview is null)
                    {
                        progress.Missing = true;
                    }
                }
                catch (Exception error) when (error is AppServicesException or IOException or GNative.Core.Imap.ImapException or GNative.Core.Sync.SyncException)
                {
                    // No thumbnail offline; the attachment itself still lists.
                }
            }

            list.Add(new ConversationAttachment(attachment.PartId, attachment.Filename, attachment.Size, attachment.MimeType, preview));
        }

        return list;
    }
}
