using System.Globalization;
using GNative.Core.Mail;
using GNative.Core.Web;
using GNative.Desktop.Design;

namespace GNative.Desktop.Reader;

/// <summary>An account the reply can be sent from.</summary>
/// <summary>
/// One entry of the reply's "From" menu: an account (<see cref="Address"/> null, its own address) or one of its send-as aliases.
/// <see cref="Key"/> is what the page sends back when the entry is picked.
/// </summary>
public sealed record ReplyFromOption(AccountId Id, string Name, AccountTint Tint, string? Address = null)
{
    private const char Separator = '\u001F';

    public string Key => Address is null ? Id.Value : Id.Value + Separator + Address.ToLowerInvariant();

    /// <summary>Reads a <see cref="Key"/> back into the account and the alias address (null for the account's own).</summary>
    public static (AccountId Account, string? Address) ParseKey(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        var at = key.IndexOf(Separator, StringComparison.Ordinal);
        return at < 0 ? (new AccountId(key), null) : (new AccountId(key[..at]), key[(at + 1)..]);
    }

    public bool Matches(AccountId account, string? address) =>
        Id == account && (address is null ? Address is null : string.Equals(Address, address, StringComparison.OrdinalIgnoreCase));
}

/// <summary>What the page needs besides the view model: the theme, the account colour and the documents of the open messages.</summary>
public sealed record PageContext(GnTheme Theme, AccountTint Tint, IReadOnlyList<ReplyFromOption> FromOptions, ConversationDocuments Documents);

/// <summary>Turns the view model into the data the conversation page draws (<see cref="PageState"/>).</summary>
public static class ConversationPageBuilder
{
    /// <summary>Largest thumbnail that is sent to the page as a data: URL; bigger images show as a file chip.</summary>
    public const int MaxThumbnailBytes = 400_000;

    private static readonly HashSet<string> ThumbnailTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/png", "image/jpeg", "image/gif", "image/webp", "image/bmp",
    };

    public static MessageAppearance AppearanceFor(GnTheme theme) => new(
        theme == GnTheme.Dark,
        GnToken.Text.Hex(theme),
        GnToken.Text2.Hex(theme),
        GnToken.AccN.Hex(theme),
        GnToken.Border.Hex(theme),
        GnToken.BgInset.Hex(theme),
        MessageDarkMode.Automatic,
        GnToken.BgSurface.Hex(theme));

    public static IReadOnlyDictionary<string, string> ThemeVars(GnTheme theme) =>
        GnTokens.All.ToDictionary(token => "--" + token.DesignName(), token => token.Hex(theme));

    /// <param name="model">The reader state.</param>
    /// <param name="context">Theme, account colour and the documents of the open messages.</param>
    /// <param name="pageReplyText">The reply text the page last reported; when it equals the model's, the state omits it.</param>
    public static PageState Build(ConversationViewModel model, PageContext context, string? pageReplyText = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(context);
        var theme = context.Theme;
        var baseState = new PageState
        {
            IsDark = theme == GnTheme.Dark,
            Tint = context.Tint.Hex(theme),
            Vars = ThemeVars(theme),
            Zoom = model.Zoom,
            Gen = context.Documents.Generation,
        };
        switch (model.Phase)
        {
            case ConversationPhase.Loading:
                return baseState with { Phase = "loading" };
            case ConversationPhase.Failed:
                return baseState with { Phase = "failed" };
            case ConversationPhase.Loaded loaded:
                return Loaded(model, context, loaded.Content, baseState, pageReplyText);
            default:
                return baseState with { Phase = "none" };
        }
    }

    private static PageState Loaded(
        ConversationViewModel model, PageContext context, ConversationContent content, PageState state, string? pageReplyText)
    {
        var zone = model.Zone;
        var now = model.Now;
        var count = ConversationFormatting.MessageCountText(content.Messages, now, zone);
        var header = new PageHeader(
            content.Subject,
            content.AccountName,
            content.Mailbox,
            [.. content.Labels.Select(label => new PageChip(label.Title, label.ColorHex))],
            count,
            content.SnoozedUntil is { } until ? ConversationFormatting.SnoozeText(until, zone) : null);

        var entries = model.Entries;
        var line = ConversationLayout.Line(entries.Count, model.ReplyState, model.IsNewDraft);
        var appearance = AppearanceFor(context.Theme);
        var rows = new List<PageRow>();
        var openIndexes = new HashSet<int>();
        for (var position = 0; position < entries.Count; position++)
        {
            var above = position == 0 ? null : Style(line[position - 1]);
            var below = Style(line[position]);
            switch (entries[position])
            {
                case ConversationEntry.Message(var id, var display):
                    if (model.Message(id) is not { } message)
                    {
                        continue;
                    }

                    var index = IndexOf(content, id);
                    if (message.IsDraft && !model.IsNewDraft)
                    {
                        rows.Add(new PageRow
                        {
                            Kind = "draft",
                            Id = id,
                            Above = above,
                            Below = below,
                            Initials = message.Sender.Initials,
                            Filled = true,
                            Text = message.Snippet.Trim(),
                        });
                    }
                    else
                    {
                        var open = display == MessageDisplay.Card;
                        if (open)
                        {
                            openIndexes.Add(index);
                        }

                        rows.Add(MessageRow(model, context, content, message, index, open, above, below, appearance));
                    }

                    break;
                case ConversationEntry.Earlier earlier:
                    rows.Add(new PageRow
                    {
                        Kind = "earlier",
                        Id = earlier.Id,
                        Above = above,
                        Below = below,
                        Count = earlier.HiddenIds.Count,
                        Participants = earlier.Participants,
                        Range = earlier.Range,
                    });
                    break;
            }
        }

        for (var index = 0; index < content.Messages.Count; index++)
        {
            if (!openIndexes.Contains(index))
            {
                context.Documents.Release(index);
            }
        }

        return state with
        {
            Phase = "loaded",
            Header = header,
            Banner = Banner(content),
            Summary = Summary(model.Summary),
            Rows = rows,
            Reply = Reply(model, context, content, line.Count > 0 ? Style(line[^1]) : "dashed", pageReplyText),
        };
    }

    private static PageRow MessageRow(
        ConversationViewModel model, PageContext context, ConversationContent content, ConversationMessage message, int index,
        bool open, string? above, string? below, MessageAppearance appearance)
    {
        var zone = model.Zone;
        var row = new PageRow
        {
            Kind = "message",
            Id = message.Id,
            Display = open ? "card" : "collapsed",
            Above = above,
            Below = below,
            Initials = message.Sender.Initials,
            Filled = message.Sender.IsMe || message.IsUnread,
            Sender = message.Sender.DisplayName,
            DateText = ConversationFormatting.MessageDate(message.Date, model.Now, zone),
        };
        if (!open)
        {
            return row with { Snippet = message.Snippet, Unread = message.IsUnread };
        }

        var slot = context.Documents.Prepare(model, message, index, appearance);
        var detailsOpen = model.DetailsOpen.Contains(message.Id);
        return row with
        {
            SenderEmail = message.Sender.IsMe ? null : message.Sender.Email,
            Recipients = ConversationFormatting.RecipientSummary(message.To, message.Cc),
            DetailsOpen = detailsOpen,
            Details = detailsOpen ? Details(message, zone) : null,
            Starred = message.IsStarred,
            CanLook = message.Html is not null,
            OnPaper = model.IsOnPaper(message.Id),
            HasQuote = message.QuotedHtml is not null || message.QuotedText is not null,
            QuoteOpen = model.QuoteOpen.Contains(message.Id),
            CanUnsubscribe = message.Unsubscribe is not null,
            CanDownload = message.Attachments.Count > 0,
            Attachments = Attachments(message),
            Remote = Remote(model, message, slot),
            Doc = slot.Index,
            Rev = slot.Revision,
        };
    }

    private static string Formatted(ConversationParticipant person) => person.Name.Length == 0 ? person.Email : $"{person.Name} <{person.Email}>";

    private static List<PageDetail> Details(ConversationMessage message, TimeZoneInfo zone)
    {
        var rows = new List<PageDetail>
        {
            new("From", $"{message.Sender.DisplayName} <{message.Sender.Email}>"),
            new("To", string.Join(", ", message.To.Select(person => Formatted(person)))),
        };
        if (message.Cc.Count > 0)
        {
            rows.Add(new PageDetail("Cc", string.Join(", ", message.Cc.Select(person => Formatted(person)))));
        }

        var local = TimeZoneInfo.ConvertTime(message.Date, zone).DateTime;
        rows.Add(new PageDetail("Date", local.ToString("dddd, MMMM d, yyyy 'at' HH:mm", CultureInfo.InvariantCulture)));
        return rows;
    }

    private static PageAttachments? Attachments(ConversationMessage message)
    {
        if (message.Attachments.Count == 0)
        {
            return null;
        }

        // Only raster formats become thumbnails: the bytes go into a data: URL, and a sender chooses the type.
        var thumbs = message.Attachments
            .Where(a => a.IsImage && a.PreviewData is { Length: > 0 and <= MaxThumbnailBytes } && ThumbnailTypes.Contains(a.MimeType))
            .ToList();
        var thumbIds = thumbs.Select(a => a.Id).ToHashSet(StringComparer.Ordinal);
        var files = message.Attachments.Where(a => !thumbIds.Contains(a.Id)).ToList();
        var summary = message.Attachments.Count > 1 || thumbs.Count == 1
            ? ConversationFormatting.AttachmentSummary(message.Attachments)
            : null;
        return new PageAttachments(
            [.. thumbs.Select(a => new PageThumb(a.Id, a.Filename, a.SizeText, $"data:{a.MimeType};base64,{Convert.ToBase64String(a.PreviewData!.Value.Span)}"))],
            [.. files.Select(a => new PageFile(a.Id, a.Filename, a.SizeText, IconOf(a.MimeType)))],
            summary);
    }

    private static string IconOf(string mime) =>
        mime == "application/pdf" ? "pdf" : mime.StartsWith("image/", StringComparison.Ordinal) ? "image" : mime.Contains("zip", StringComparison.Ordinal) ? "zip" : "file";

    private static PageRemote? Remote(ConversationViewModel model, ConversationMessage message, MessageSlot slot)
    {
        var report = slot.Document.Report;
        var loaded = model.RemoteContentFor(message.Id) == RemoteContent.ImagesAllowed;
        var showTrackers = model.ReadingPreferences().ShowTrackerCount;
        var blockedImages = report.HasBlockedImages && !loaded;
        if (!blockedImages && !(report.BlockedTrackers.Count > 0 && showTrackers))
        {
            return null;
        }

        return new PageRemote(
            blockedImages ? "Remote images are blocked" : "Tracking blocked",
            report.BlockedTrackers,
            report.BlockedTrackers.Count > 0 && showTrackers,
            blockedImages);
    }

    private static PageBanner? Banner(ConversationContent content)
    {
        if (LoginCodeBanner.Latest(content.Messages) is not { } banner)
        {
            return null;
        }

        return banner.Kind switch
        {
            LoginCodeKind.Code code => new PageBanner("code", LoginCodeBanner.Groups(code.Value), banner.Caption, LoginCodeBanner.AccessibilityLabel(code.Value), banner.MessageId),
            _ => new PageBanner("link", [], banner.Caption, "Sign-in link", banner.MessageId),
        };
    }

    private static PageSummary? Summary(SummaryState state) => state switch
    {
        SummaryState.Loading => new PageSummary("loading", []),
        SummaryState.Text text => new PageSummary("text", SplitHighlights(text.Value)),
        SummaryState.Failed => new PageSummary("failed", []),
        SummaryState.NeedsSetup => new PageSummary("needsSetup", []),
        _ => null,
    };

    /// <summary>The summary marks highlights between the two bracket characters; they become bold (the marks themselves never show).</summary>
    internal static IReadOnlyList<PageSegment> SplitHighlights(string text)
    {
        const char Open = '\u27E6';
        const char Close = '\u27E7';
        var result = new List<PageSegment>();
        var current = new System.Text.StringBuilder();
        var highlighted = false;

        void Flush(bool marked)
        {
            if (current.Length > 0)
            {
                result.Add(new PageSegment(current.ToString(), marked));
                current.Clear();
            }
        }

        foreach (var character in text)
        {
            if (character == Open && !highlighted)
            {
                Flush(false);
                highlighted = true;
            }
            else if (character == Close && highlighted)
            {
                Flush(true);
                highlighted = false;
            }
            else if (character is not (Open or Close))
            {
                current.Append(character);
            }
        }

        Flush(highlighted);
        return result;
    }

    private static PageReply Reply(
        ConversationViewModel model, PageContext context, ConversationContent content, string above, string? pageReplyText)
    {
        var target = model.ReplyAllSelected ? "all" : content.ReplyTarget?.FirstName ?? string.Empty;
        var selected = model.FromAccount ?? content.Key.Account;
        // An alias that is no longer offered falls back to the account's own address.
        var picked = context.FromOptions.FirstOrDefault(option => option.Matches(selected, model.FromAddress))
            ?? context.FromOptions.FirstOrDefault(option => option.Matches(selected, null));
        var from = context.FromOptions.Select(option => new PageFrom(option.Key, option.Name, option == picked)).ToList();
        var current = picked ?? context.FromOptions.FirstOrNone();
        return new PageReply
        {
            Text = pageReplyText is not null && pageReplyText == model.ReplyText ? null : model.ReplyText,
            Placeholder = target.Length == 0 ? "Reply…" : $"Reply to {target}…",
            Focused = model.IsReplyFocused,
            All = model.ReplyAllSelected,
            Targets = model.ReplyAllSelected
                ? content.ReplyAllNames
                : content.ReplyTarget is { } who ? [who.DisplayName] : [],
            Suggestions = model.Suggestions,
            ShowSuggestions = model.Suggestions.Count > 0 && model.ReplyText.Length == 0 && !model.IsNewDraft,
            Progress = model.Progress switch
            {
                ReplyProgress.Sending => "sending",
                ReplyProgress.Failed => "failed",
                _ => "editing",
            },
            From = from,
            FromName = current?.Name ?? content.AccountName,
            FromTint = (current?.Tint ?? context.Tint).Hex(context.Theme),
            QueuedOffline = model.ReplyState == ReplyState.QueuedOffline,
            Offline = model.IsOffline,
            ShowRecipients = model.IsReplyFocused || model.ReplyText.Length > 0,
            IsEmpty = model.ReplyText.Length == 0,
            Above = above,
        };
    }

    private static int IndexOf(ConversationContent content, string id)
    {
        for (var index = 0; index < content.Messages.Count; index++)
        {
            if (content.Messages[index].Id == id)
            {
                return index;
            }
        }

        return -1;
    }

    private static string Style(LineStyle style) => style == LineStyle.Solid ? "solid" : "dashed";
}
