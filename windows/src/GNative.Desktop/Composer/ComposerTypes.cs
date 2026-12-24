using System.Text.RegularExpressions;
using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Core.Web;
using GNative.Desktop.Reader;

namespace GNative.Desktop.Composer;

/// <summary>Composer helpers on the shared mailbox type (ported from ComposerTypes.swift).</summary>
public static partial class ComposerAddresses
{
    /// <summary>The key an address is compared by.</summary>
    public static string Id(this EmailAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return address.Email.ToLowerInvariant();
    }

    public static string DisplayName(this EmailAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return string.IsNullOrEmpty(address.Name) ? address.Email : address.Name;
    }

    public static string FirstName(this EmailAddress address) =>
        address.DisplayName().Split([' ', '@'], StringSplitOptions.RemoveEmptyEntries) is { Length: > 0 } words ? words[0] : string.Empty;

    public static string LastName(this EmailAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        var words = (address.Name ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.Length > 1 ? words[^1] : string.Empty;
    }

    public static string Initials(this EmailAddress address)
    {
        var letters = address.DisplayName().Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(word => char.IsLetter(word[0])).Take(2).Select(word => word[0]);
        return new string([.. letters]).ToUpperInvariant();
    }

    /// <summary>"Name &lt;address&gt;" or the bare address.</summary>
    public static string Formatted(this EmailAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return string.IsNullOrEmpty(address.Name) ? address.Email : $"{address.Name} <{address.Email}>";
    }

    /// <summary>Plain address check: one @, a dot in the domain, no spaces or list separators.</summary>
    public static bool IsValid(this EmailAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return IsValidAddress(address.Email);
    }

    public static bool IsValidAddress(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return AddressPattern().IsMatch(text);
    }

    /// <summary>Reads "a@b.example", "Name &lt;a@b.example&gt;" or "\"Name\" &lt;a@b.example&gt;". Null when there is no address.</summary>
    public static EmailAddress? Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var trimmed = text.Trim();
        if (trimmed.Length == 0)
        {
            return null;
        }

        var open = trimmed.LastIndexOf('<');
        var close = trimmed.LastIndexOf('>');
        if (open >= 0 && close > open)
        {
            var address = trimmed[(open + 1)..close].Trim(' ', '\t');
            var name = trimmed[..open].Trim(' ', '"', '\'', '\t', '\n', '\r');
            return address.Contains('@', StringComparison.Ordinal) ? new EmailAddress(address, name.Length == 0 ? null : name) : null;
        }

        return trimmed.Contains('@', StringComparison.Ordinal) && !trimmed.Contains(' ', StringComparison.Ordinal)
            ? new EmailAddress(trimmed)
            : null;
    }

    /// <summary>Splits "a@x.example, Name &lt;b@y.example&gt;; c@z.example" into addresses (pieces without an address are dropped).</summary>
    public static IReadOnlyList<EmailAddress> ParseList(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var pieces = new List<string>();
        var current = new System.Text.StringBuilder();
        var depth = 0;
        var quoted = false;
        foreach (var character in text)
        {
            if (character == '"')
            {
                quoted = !quoted;
            }

            if (!quoted && character == '<')
            {
                depth++;
            }

            if (!quoted && character == '>')
            {
                depth = Math.Max(depth - 1, 0);
            }

            if (!quoted && depth == 0 && character is ',' or ';' or '\n')
            {
                pieces.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(character);
            }
        }

        pieces.Add(current.ToString());
        return [.. pieces.Select(Parse).OfType<EmailAddress>()];
    }

    [GeneratedRegex("""^[^\s@<>,;"()]+@[^\s@<>,;"()]+\.[^\s@<>,;"()]{2,}$""", RegexOptions.None, matchTimeoutMilliseconds: 500)]
    private static partial Regex AddressPattern();
}

/// <summary>Where the recipient fields get suggestions from.</summary>
public interface IContactSuggesting
{
    Task<IReadOnlyList<ContactSuggestion>> SuggestionsAsync(string query, int limit, CancellationToken cancellationToken = default);
}

/// <summary>One way to send: an account, with its main address or an alias.</summary>
public sealed record ComposerSender(AccountId AccountId, string AccountName, string Name, string Email, bool IsAlias = false)
{
    public string Id => $"{AccountId.Value}/{Email.ToLowerInvariant()}";

    public EmailAddress Address => new(Email, Name.Length == 0 ? null : Name);
}

public sealed record ComposerSignature(string Id, string Name, string Html);

public sealed record ComposerTemplate(string Id, string Name, string? Subject, string BodyHtml);

public sealed record ComposerAttachment(string Filename, long ByteCount, string MimeType)
{
    public string Id { get; init; } = Guid.NewGuid().ToString();

    /// <summary>The file the bytes are read from when the message is sent.</summary>
    public string? FilePath { get; init; }

    public bool IsImage => MimeType.StartsWith("image/", StringComparison.Ordinal);

    public string SizeText => ConversationFormatting.Size(ByteCount);
}

public enum ComposerMode
{
    New,
    Reply,
    ReplyAll,
    Forward,
}

public static class ComposerModeExtensions
{
    public static bool IsReply(this ComposerMode mode) => mode is ComposerMode.Reply or ComposerMode.ReplyAll;
}

/// <summary>The message being answered or forwarded.</summary>
public sealed record ReplySource(
    ThreadKey ThreadKey,
    string MessageId,
    EmailAddress Sender,
    string Subject,
    DateTimeOffset Date)
{
    public EmailAddress? ReplyTo { get; init; }

    public IReadOnlyList<EmailAddress> To { get; init; } = [];

    public IReadOnlyList<EmailAddress> Cc { get; init; } = [];

    public string? Html { get; init; }

    public string PlainText { get; init; } = string.Empty;
}

/// <summary>What the composer hands to the domain to send (MIME assembly lives in the engine).</summary>
public sealed record OutgoingDraft
{
    public required Guid DraftId { get; init; }

    public required ComposerSender From { get; init; }

    public IReadOnlyList<EmailAddress> To { get; init; } = [];

    public IReadOnlyList<EmailAddress> Cc { get; init; } = [];

    public IReadOnlyList<EmailAddress> Bcc { get; init; } = [];

    public string Subject { get; init; } = string.Empty;

    public string Html { get; init; } = string.Empty;

    public string PlainText { get; init; } = string.Empty;

    public IReadOnlyList<ComposerAttachment> Attachments { get; init; } = [];

    public string? SignatureId { get; init; }

    public ComposerMode Mode { get; init; }

    public ThreadKey? InReplyTo { get; init; }

    public string? InReplyToMessageId { get; init; }

    /// <summary>Null: send now (after the undo window).</summary>
    public DateTimeOffset? ScheduledAt { get; init; }
}

public enum DraftStateKind
{
    Unsaved,
    Saving,
    Saved,
    Failed,
}

public readonly record struct DraftState(DraftStateKind Kind, DateTimeOffset? SavedAt = null)
{
    public static DraftState Unsaved => new(DraftStateKind.Unsaved);

    public static DraftState Saving => new(DraftStateKind.Saving);

    public static DraftState Failed => new(DraftStateKind.Failed);

    public static DraftState Saved(DateTimeOffset at) => new(DraftStateKind.Saved, at);
}

/// <summary>Everything the composer asks of the app. Typed; the domain acts on them.</summary>
public abstract record ComposerIntent
{
    private ComposerIntent()
    {
    }

    public sealed record Send(OutgoingDraft Draft) : ComposerIntent;

    public sealed record SaveDraft(OutgoingDraft Draft) : ComposerIntent;

    public sealed record Discard(Guid DraftId) : ComposerIntent;

    public sealed record PopOut(Guid DraftId) : ComposerIntent;

    public sealed record PickAttachment(Guid DraftId) : ComposerIntent;

    public sealed record PickImage(Guid DraftId) : ComposerIntent;

    public sealed record RemoveAttachment(Guid DraftId, string AttachmentId) : ComposerIntent;
}
