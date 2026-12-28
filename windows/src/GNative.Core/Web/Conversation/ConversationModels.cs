using System.Globalization;
using GNative.Core.Mail;
using GNative.Core.Model;

namespace GNative.Core.Web;

// Presentation models of the conversation reader. They know nothing about the store: the view model maps the store and MIME
// types into them (same split as the Mac app).

public sealed record ConversationParticipant(string Name, string Email, bool IsMe = false)
{
    /// <summary>Name to show: "You" for the account owner, else the name, else the address.</summary>
    public string DisplayName => IsMe ? "You" : Name.Length == 0 ? Email : Name;

    public string FirstName => IsMe
        ? "you"
        : (Name.Length == 0 ? Email : Name).Split([' ', '@'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty;

    /// <summary>Up to two initials.</summary>
    public string Initials
    {
        get
        {
            var source = Name.Length == 0 ? Email : Name;
            var initials = source.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Where(word => char.IsLetter(word, 0))
                .Take(2)
                .Select(word => new StringInfo(word).SubstringByTextElements(0, 1));
            return string.Concat(initials).ToUpperInvariant();
        }
    }
}

public sealed record ConversationAttachment(string Id, string Filename, long ByteCount, string MimeType, ReadOnlyMemory<byte>? PreviewData = null)
{
    public bool IsImage => MimeType.StartsWith("image/", StringComparison.Ordinal);

    /// <summary>"212 KB", "3.1 MB".</summary>
    public string SizeText => ConversationFormatting.Size(ByteCount);
}

/// <summary>How a mailing-list message can be left (RFC 8058 / 2369), strongest first.</summary>
public abstract record ConversationUnsubscribe
{
    private ConversationUnsubscribe()
    {
    }

    /// <summary>POST <c>List-Unsubscribe=One-Click</c>: no page to open.</summary>
    public sealed record OneClick(Uri Url) : ConversationUnsubscribe;

    public sealed record WebPage(Uri Url) : ConversationUnsubscribe;

    public sealed record Mailto(string Address, string? Subject = null) : ConversationUnsubscribe;
}

public sealed record ConversationMessage
{
    private readonly string? _snippet;

    public required string Id { get; init; }

    public required ConversationParticipant Sender { get; init; }

    public required DateTimeOffset Date { get; init; }

    public IReadOnlyList<ConversationParticipant> To { get; init; } = [];

    public IReadOnlyList<ConversationParticipant> Cc { get; init; } = [];

    /// <summary>Defaults to the first line of <see cref="PlainText"/>.</summary>
    public string Snippet
    {
        get => _snippet ?? (PlainText.Split(['\n', '\r', '\u0085', '\u2028', '\u2029'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? string.Empty);
        init => _snippet = value;
    }

    public string? Html { get; init; }

    public string PlainText { get; init; } = string.Empty;

    public IReadOnlyList<ConversationAttachment> Attachments { get; init; } = [];

    /// <summary>Inline parts by Content-ID (<c>cid:</c>).</summary>
    public IReadOnlyDictionary<string, InlineResource> Inline { get; init; } = new Dictionary<string, InlineResource>();

    public bool IsStarred { get; init; }

    public bool IsUnread { get; init; }

    public bool IsDraft { get; init; }

    /// <summary>The part of the body the sender quoted ("On … wrote:"), kept apart so the reader can collapse it.</summary>
    public string? QuotedHtml { get; init; }

    public string? QuotedText { get; init; }

    public ConversationUnsubscribe? Unsubscribe { get; init; }

    /// <summary>A sign-in code found in the message, for the "Copy code" pill.</summary>
    public string? LoginCode { get; init; }

    /// <summary>A magic sign-in link found in the message (when it has no code), for the "Open Sign-in Link" banner.</summary>
    public Uri? LoginLink { get; init; }

    /// <summary>A cached sender photo or logo (the avatar service), a file on disk.</summary>
    public string? AvatarPath { get; init; }

    /// <summary>The body is not in the store yet (its download is running in the background): the header and snippet show, the body fills in when it lands.</summary>
    public bool IsLoadingBody { get; init; }
}

public sealed record ConversationChip(string Id, string Title, string? ColorHex = null);

public sealed record ConversationContent
{
    public required ThreadKey Key { get; init; }

    public required string Subject { get; init; }

    public required string AccountName { get; init; }

    public required IReadOnlyList<ConversationMessage> Messages { get; init; }

    public string Mailbox { get; init; } = "Inbox";

    /// <summary>Gmail label ids of the thread (<c>SPAM</c> decides whether remote images load). Empty when the provider does not know them.</summary>
    public IReadOnlySet<string> LabelIds { get; init; } = new HashSet<string>();

    public IReadOnlyList<ConversationChip> Labels { get; init; } = [];

    public DateTimeOffset? SnoozedUntil { get; init; }

    /// <summary>Quick replies.</summary>
    public IReadOnlyList<string> Suggestions { get; init; } = [];

    /// <summary>The account's own name and address, for "to me" and the From picker.</summary>
    public string MeName { get; init; } = string.Empty;

    public string MeEmail { get; init; } = string.Empty;

    /// <summary>Whom a reply goes to: the sender of the last message that is not mine, else of the last one.</summary>
    public ConversationParticipant? ReplyTarget =>
        (Messages.LastOrDefault(message => !message.Sender.IsMe) ?? (Messages.Count > 0 ? Messages[^1] : null))?.Sender;

    /// <summary>Everyone else on the last message, for Reply all.</summary>
    public IReadOnlyList<string> ReplyAllNames
    {
        get
        {
            if (Messages.Count == 0)
            {
                return [];
            }

            var last = Messages[^1];
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var names = new List<string>();
            foreach (var person in new[] { last.Sender }.Concat(last.To).Concat(last.Cc))
            {
                if (!person.IsMe && seen.Add(person.Email.ToLowerInvariant()))
                {
                    names.Add(person.Name.Length == 0 ? person.Email : person.Name);
                }
            }

            return names;
        }
    }
}

/// <summary>Everything the reader can ask the app to do. Typed, with the conversation and, when it applies, the message.</summary>
public abstract record ConversationIntent
{
    private ConversationIntent()
    {
    }

    public sealed record Reply(ThreadKey Key, string MessageId) : ConversationIntent;

    public sealed record ReplyAll(ThreadKey Key, string MessageId) : ConversationIntent;

    public sealed record Forward(ThreadKey Key, string MessageId) : ConversationIntent;

    public sealed record SetStarred(ThreadKey Key, string MessageId, bool Starred) : ConversationIntent;

    public sealed record MarkUnreadFromHere(ThreadKey Key, string MessageId) : ConversationIntent;

    public sealed record ShowOriginal(ThreadKey Key, string MessageId) : ConversationIntent;

    public sealed record PrintMessage(ThreadKey Key, string MessageId) : ConversationIntent;

    public sealed record DownloadAttachments(ThreadKey Key, string MessageId) : ConversationIntent;

    public sealed record TrashMessage(ThreadKey Key, string MessageId) : ConversationIntent;

    public sealed record SaveAttachment(ThreadKey Key, string MessageId, string AttachmentId) : ConversationIntent;

    public sealed record OpenAttachment(ThreadKey Key, string MessageId, string AttachmentId) : ConversationIntent;

    public sealed record Unsnooze(ThreadKey Key) : ConversationIntent;

    /// <summary>Send the inline reply from <paramref name="FromAccount"/>; <paramref name="FromAddress"/> is one of its aliases, null for the account's own address.</summary>
    public sealed record SendReply(ThreadKey Key, string Text, AccountId FromAccount, string? FromAddress = null) : ConversationIntent;

    public sealed record PopOutReply(ThreadKey Key, string Text) : ConversationIntent;

    public sealed record DraftWithAI(ThreadKey Key) : ConversationIntent;

    public sealed record MoreIdeas(ThreadKey Key) : ConversationIntent;

    public sealed record ComposeTo(string Address) : ConversationIntent;

    public sealed record RetryLoad(ThreadKey Key) : ConversationIntent;

    public sealed record Unsubscribe(ThreadKey Key, string MessageId) : ConversationIntent;

    public sealed record CopyCode(string Code) : ConversationIntent;

    public sealed record OpenSignInLink(ThreadKey Key, Uri Url) : ConversationIntent;

    public sealed record Summarize(ThreadKey Key) : ConversationIntent;
}
