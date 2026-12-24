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
public sealed class LiveConversationProvider : IConversationProvider
{
    /// <summary>Inline images larger than this are not fetched for the page (they load when the user opens the attachment).</summary>
    public const int MaxInlineBytes = 4_000_000;

    /// <summary>Image attachments up to this size get a thumbnail.</summary>
    public const int MaxPreviewBytes = 2_500_000;

    private readonly AppServices _services;
    private readonly AvatarResolver? _avatars;

    public LiveConversationProvider(AppServices services, AvatarResolver? avatars = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
        _avatars = avatars;
    }

    public async Task<ConversationContent> GetConversationAsync(ThreadKey key, CancellationToken cancellationToken)
    {
        var store = _services.Store;
        // Pages download headers and snippets only; the bodies of a conversation come when it is opened.
        await _services.EnsureFullThreadAsync(key.Account, key.ThreadId, cancellationToken).ConfigureAwait(false);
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
        foreach (var message in stored)
        {
            messages.Add(await BuildAsync(message, account.Id, me, cancellationToken).ConfigureAwait(false));
        }

        var labelIds = (thread?.LabelIds ?? [.. stored.SelectMany(message => message.LabelIds)]).ToHashSet(StringComparer.Ordinal);
        var chips = labels
            .Where(label => label.Kind == LabelKind.User && labelIds.Contains(label.Id))
            .Select(label => new ConversationChip(label.Id, label.Name, label.ColorBackground))
            .ToList();
        return new ConversationContent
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

    private async Task<ConversationMessage> BuildAsync(Message message, AccountId account, string me, CancellationToken cancellationToken)
    {
        var content = await _services.MessageContentAsync(account, message.Id, cancellationToken).ConfigureAwait(false);
        var html = content?.Html;
        var plain = content?.PlainText ?? HtmlText.DecodeSnippet(message.Snippet);
        var htmlSplit = html is null ? null : QuoteDetector.SplitHtml(html);
        var textSplit = html is null && content?.Text is not null ? QuoteDetector.SplitText(plain) : null;
        var inline = await InlineResourcesAsync(content, html, account, message.Id, cancellationToken).ConfigureAwait(false);
        var attachments = await AttachmentListAsync(message, account, cancellationToken).ConfigureAwait(false);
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
        };
    }

    private async Task<IReadOnlyDictionary<string, InlineResource>> InlineResourcesAsync(
        MessageContent? content, string? html, AccountId account, string messageId, CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, InlineResource>(StringComparer.Ordinal);
        if (content is null || html is null || !html.Contains("cid:", StringComparison.OrdinalIgnoreCase))
        {
            return result;
        }

        foreach (var image in content.InlineImages.Where(image => image.Size <= MaxInlineBytes))
        {
            if (await _services.InlineImageDataAsync(account, messageId, image, cancellationToken).ConfigureAwait(false) is { } data)
            {
                result[image.ContentId] = new InlineResource(data, image.ContentType);
            }
        }

        return result;
    }

    private async Task<IReadOnlyList<ConversationAttachment>> AttachmentListAsync(Message message, AccountId account, CancellationToken cancellationToken)
    {
        var list = new List<ConversationAttachment>();
        foreach (var attachment in message.Attachments.Where(attachment => !attachment.IsInline && attachment.Filename.Length > 0))
        {
            ReadOnlyMemory<byte>? preview = null;
            if (attachment.MimeType.StartsWith("image/", StringComparison.Ordinal) && attachment.Size <= MaxPreviewBytes && attachment.AttachmentId is { } id)
            {
                try
                {
                    preview = await _services.AttachmentDataAsync(account, message.Id, attachment.PartId, id, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception error) when (error is AppServicesException or HttpRequestException or IOException or GNative.Core.Gmail.GmailException)
                {
                    // No thumbnail offline; the attachment itself still lists.
                }
            }

            list.Add(new ConversationAttachment(attachment.PartId, attachment.Filename, attachment.Size, attachment.MimeType, preview));
        }

        return list;
    }
}
