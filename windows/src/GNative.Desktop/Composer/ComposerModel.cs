using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Core.Web;
using GNative.Desktop.Reader;
using GNative.Desktop.ViewModels;

namespace GNative.Desktop.Composer;

public abstract record SendBlocker
{
    private SendBlocker()
    {
    }

    public sealed record NoRecipients : SendBlocker;

    public sealed record InvalidAddress(string Address) : SendBlocker;

    public sealed record AlreadySending : SendBlocker;
}

public enum SendWarning
{
    EmptySubject,
    EmptyBody,
}

public enum RecipientField
{
    To,
    Cc,
    Bcc,
}

/// <summary>
/// State of one message being written, shared by the right-hand panel and the own window (ported from ComposerModel.swift). It
/// knows nothing about the store or the web view: the editor reports the body, the app turns <see cref="ComposerIntent"/>s into work.
/// </summary>
public sealed class ComposerModel : ObservableObject
{
    private readonly Func<DateTimeOffset> _clock;
    private readonly IReadOnlyDictionary<AccountId, string> _defaultSignatures;
    private readonly List<ComposerSender> _senders;
    private readonly List<ComposerAttachment> _attachments = [];
    private ComposerSender _from;
    private IReadOnlyList<EmailAddress> _to;
    private IReadOnlyList<EmailAddress> _cc = [];
    private IReadOnlyList<EmailAddress> _bcc = [];
    private string _subject;
    private bool _signatureIsAutomatic = true;
    private DraftState _draftState = DraftState.Unsaved;

    public ComposerModel(
        IReadOnlyList<ComposerSender> senders,
        ComposerMode mode = ComposerMode.New,
        ReplySource? source = null,
        ComposerSender? preferredSender = null,
        IReadOnlyDictionary<AccountId, IReadOnlyList<ComposerSignature>>? signatures = null,
        IReadOnlyDictionary<AccountId, string>? defaultSignatures = null,
        IReadOnlyList<ComposerTemplate>? templates = null,
        IReadOnlyList<EmailAddress>? initialTo = null,
        TimeZoneInfo? zone = null,
        Func<DateTimeOffset>? clock = null)
    {
        ArgumentNullException.ThrowIfNull(senders);
        if (senders.Count == 0)
        {
            throw new ArgumentException("A composer needs at least one sender.", nameof(senders));
        }

        Mode = mode;
        Source = source;
        _senders = [.. senders];
        Signatures = signatures ?? new Dictionary<AccountId, IReadOnlyList<ComposerSignature>>();
        _defaultSignatures = defaultSignatures ?? new Dictionary<AccountId, string>();
        Templates = templates ?? [];
        Zone = zone ?? TimeZoneInfo.Local;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _from = InitialSender(mode, source, senders, preferredSender);
        SelectedSignatureId = _defaultSignatures.GetValueOrDefault(_from.AccountId)
            ?? Signatures.GetValueOrDefault(_from.AccountId)?.FirstOrNone()?.Id;
        if (source is not null && mode != ComposerMode.New)
        {
            var mine = senders.Select(sender => sender.Email.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
            var people = ComposerReply.Recipients(mode, source, mine);
            _to = people.To;
            _cc = people.Cc;
            ShowsCc = people.Cc.Count > 0;
            _subject = ComposerReply.Subject(mode, source.Subject);
            BodyHtml = ComposerReply.QuoteHtml(mode, source, Zone);
        }
        else
        {
            _to = initialTo ?? [];
            _subject = string.Empty;
            BodyHtml = string.Empty;
        }
    }

    public Guid Id { get; } = Guid.NewGuid();

    public ComposerMode Mode { get; }

    public ReplySource? Source { get; }

    public IReadOnlyList<ComposerSender> Senders => _senders;

    public IReadOnlyDictionary<AccountId, IReadOnlyList<ComposerSignature>> Signatures { get; }

    public IReadOnlyList<ComposerTemplate> Templates { get; }

    public TimeZoneInfo Zone { get; }

    /// <summary>The host handles what the composer asks of the domain here.</summary>
    public Action<ComposerIntent> OnIntent { get; set; } = static _ => { };

    /// <summary>Who sends. Changing it swaps the signature (unless the user picked one) and, through <see cref="AccountId"/>, the colour.</summary>
    public ComposerSender From
    {
        get => _from;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (_from == value)
            {
                return;
            }

            _from = value;
            if (_signatureIsAutomatic)
            {
                SelectedSignatureId = DefaultSignatureId(value.AccountId);
            }

            SignatureRevision++;
            MarkEdited();
            Raise(string.Empty);
        }
    }

    public IReadOnlyList<EmailAddress> To
    {
        get => _to;
        set => Edit(ref _to, value);
    }

    public IReadOnlyList<EmailAddress> Cc
    {
        get => _cc;
        set => Edit(ref _cc, value);
    }

    public IReadOnlyList<EmailAddress> Bcc
    {
        get => _bcc;
        set => Edit(ref _bcc, value);
    }

    public bool ShowsCc { get; set; }

    public bool ShowsBcc { get; set; }

    public string Subject
    {
        get => _subject;
        set
        {
            if (_subject == value)
            {
                return;
            }

            _subject = value;
            MarkEdited();
            Raise(string.Empty);
        }
    }

    /// <summary>Editor HTML, kept in step by the editor bridge.</summary>
    public string BodyHtml { get; set; }

    public bool BodyIsEmpty { get; set; } = true;

    public IReadOnlyList<ComposerAttachment> Attachments => _attachments;

    public string? SelectedSignatureId { get; private set; }

    /// <summary>Bumped whenever the editor has to rewrite the signature.</summary>
    public int SignatureRevision { get; private set; }

    public ComposerTemplate? Template { get; private set; }

    public DateTimeOffset? Schedule { get; private set; }

    public DraftState DraftState => _draftState;

    public bool IsSending { get; set; }

    /// <summary>The model was rebuilt from a sent message (undo send): its body already holds the signature.</summary>
    public bool IsRestored { get; private set; }

    /// <summary>The AI bar of the window (and the panel) is open.</summary>
    public bool IsAiBarOpen { get; set; }

    public string AiPrompt { get; set; } = string.Empty;

    public bool IsAiWriting { get; private set; }

    public AccountId AccountId => _from.AccountId;

    public DateTimeOffset Now => _clock();

    /// <summary>The account that received the message answers it; for a new message, the preferred one or the first.</summary>
    internal static ComposerSender InitialSender(ComposerMode mode, ReplySource? source, IReadOnlyList<ComposerSender> senders, ComposerSender? preferred)
    {
        if (source is not null && mode != ComposerMode.New)
        {
            var received = source.To.Concat(source.Cc).Select(address => address.Email.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
            var match = senders.FirstOrDefault(sender => sender.AccountId == source.ThreadKey.Account && received.Contains(sender.Email.ToLowerInvariant()));
            if (match is not null)
            {
                return match;
            }

            var ofAccount = senders.Where(sender => sender.AccountId == source.ThreadKey.Account).ToList();
            var account = ofAccount.FirstOrDefault(sender => !sender.IsAlias) ?? ofAccount.FirstOrDefault();
            if (account is not null)
            {
                return account;
            }
        }

        return preferred is not null ? senders.FirstOrDefault(sender => sender.Id == preferred.Id) ?? senders[0] : senders[0];
    }

    // MARK: Signature

    public IReadOnlyList<ComposerSignature> AvailableSignatures => Signatures.GetValueOrDefault(_from.AccountId) ?? [];

    public ComposerSignature? SelectedSignature => AvailableSignatures.FirstOrDefault(signature => signature.Id == SelectedSignatureId);

    private string? DefaultSignatureId(AccountId account) =>
        _defaultSignatures.GetValueOrDefault(account) ?? Signatures.GetValueOrDefault(account)?.FirstOrNone()?.Id;

    /// <summary>The user picked a signature (or "None"); from here on switching accounts keeps it.</summary>
    public void ChooseSignature(string? id)
    {
        if (id == SelectedSignatureId)
        {
            return;
        }

        SelectedSignatureId = id;
        _signatureIsAutomatic = false;
        SignatureRevision++;
        MarkEdited();
        Raise(string.Empty);
    }

    // MARK: Recipients

    public void AddRecipient(EmailAddress address, RecipientField field)
    {
        ArgumentNullException.ThrowIfNull(address);
        var current = Field(field);
        if (current.All(existing => existing.Id() != address.Id()))
        {
            SetField(field, [.. current, address]);
        }
    }

    public void RemoveRecipient(EmailAddress address, RecipientField field)
    {
        ArgumentNullException.ThrowIfNull(address);
        SetField(field, [.. Field(field).Where(existing => existing.Id() != address.Id())]);
    }

    private IReadOnlyList<EmailAddress> Field(RecipientField field) => field switch
    {
        RecipientField.To => _to,
        RecipientField.Cc => _cc,
        _ => _bcc,
    };

    private void SetField(RecipientField field, IReadOnlyList<EmailAddress> value)
    {
        switch (field)
        {
            case RecipientField.To:
                To = value;
                break;
            case RecipientField.Cc:
                Cc = value;
                break;
            default:
                Bcc = value;
                break;
        }
    }

    // MARK: Attachments

    public void AddAttachment(ComposerAttachment attachment)
    {
        ArgumentNullException.ThrowIfNull(attachment);
        _attachments.Add(attachment);
        MarkEdited();
        Raise(string.Empty);
    }

    public void RemoveAttachment(string id)
    {
        _attachments.RemoveAll(attachment => attachment.Id == id);
        OnIntent(new ComposerIntent.RemoveAttachment(Id, id));
        MarkEdited();
        Raise(string.Empty);
    }

    public string AttachmentSummary =>
        $"{_attachments.Count} file{(_attachments.Count == 1 ? string.Empty : "s")}, {ConversationFormatting.Size(_attachments.Sum(a => a.ByteCount))}";

    // MARK: Templates

    /// <summary>
    /// Applies a template: the subject (when empty and the template has one) and the body, with the variables replaced. The body is
    /// inserted by the editor; the returned text is what to insert.
    /// </summary>
    public (string? Subject, string Html) ApplyTemplate(ComposerTemplate template)
    {
        ArgumentNullException.ThrowIfNull(template);
        Template = template;
        var context = new ComposerTemplates.Context(Now, Zone)
        {
            Recipient = _to.FirstOrNone(),
            From = _from.Address,
            ParentSubject = Source?.Subject,
        };
        var newSubject = template.Subject is { } subject ? ComposerTemplates.Expand(subject, context) : null;
        if (newSubject is not null && _subject.Trim().Length == 0)
        {
            Subject = newSubject;
        }

        MarkEdited();
        return (newSubject, ComposerTemplates.Expand(template.BodyHtml, context, html: true));
    }

    // MARK: Schedule

    /// <summary>Sets "Send Later"; null goes back to sending now. A time closer than a minute is refused.</summary>
    public void SetSchedule(DateTimeOffset? date)
    {
        if (date is { } when && (when - Now).TotalSeconds < 60)
        {
            throw new ScheduleTooSoonException();
        }

        Schedule = date;
        MarkEdited();
        Raise(string.Empty);
    }

    public IReadOnlyList<SendLaterPreset> SendLaterPresets => SendLaterPreset.Presets(Now, Zone);

    // MARK: Validation and sending

    public SendBlocker? Blocker
    {
        get
        {
            if (IsSending)
            {
                return new SendBlocker.AlreadySending();
            }

            if (_to.Count == 0 && _cc.Count == 0 && _bcc.Count == 0)
            {
                return new SendBlocker.NoRecipients();
            }

            var bad = _to.Concat(_cc).Concat(_bcc).FirstOrDefault(address => !address.IsValid());
            return bad is null ? null : new SendBlocker.InvalidAddress(bad.Email);
        }
    }

    public IReadOnlyList<SendWarning> Warnings
    {
        get
        {
            var result = new List<SendWarning>();
            if (_subject.Trim().Length == 0)
            {
                result.Add(SendWarning.EmptySubject);
            }

            if (BodyIsEmpty && _attachments.Count == 0)
            {
                result.Add(SendWarning.EmptyBody);
            }

            return result;
        }
    }

    public bool CanSend => Blocker is null;

    /// <summary>"Send from Atelier" (or "Schedule from Atelier" when scheduled).</summary>
    public string SendTitle => Schedule is null ? $"Send from {_from.AccountName}" : $"Schedule from {_from.AccountName}";

    /// <summary>The message to send, from the serialized editor HTML. Null when it cannot be sent yet.</summary>
    public OutgoingDraft? MakeOutgoing(string html, string plainText) => CanSend ? Outgoing(html, plainText) : null;

    /// <summary>The message as it is now, for "Undo" after Discard: unlike <see cref="MakeOutgoing"/> it never refuses.</summary>
    public OutgoingDraft Snapshot(string html, string plainText) => Outgoing(html, plainText);

    private OutgoingDraft Outgoing(string html, string plainText) => new()
    {
        DraftId = Id,
        From = _from,
        To = _to,
        Cc = _cc,
        Bcc = _bcc,
        Subject = _subject,
        Html = html,
        PlainText = plainText,
        Attachments = [.. _attachments],
        SignatureId = SelectedSignatureId,
        Mode = Mode,
        InReplyTo = Source?.ThreadKey,
        InReplyToMessageId = Source?.MessageId,
        ScheduledAt = Schedule,
    };

    public void RequestSave(string html, string plainText)
    {
        BodyHtml = html;
        SetDraftState(DraftState.Saving);
        OnIntent(new ComposerIntent.SaveDraft(Outgoing(html, plainText)));
    }

    /// <summary>The editor reports an edit (the draft is stale).</summary>
    public void BodyEdited() => MarkEdited();

    /// <summary>"Other address...": an address the user types becomes a sender of the current account (an alias) and is selected.</summary>
    public bool UseOtherAddress(string email, string? name = null)
    {
        ArgumentNullException.ThrowIfNull(email);
        var address = email.Trim();
        if (!ComposerAddresses.IsValidAddress(address))
        {
            return false;
        }

        var existing = _senders.FirstOrDefault(sender =>
            sender.AccountId == _from.AccountId && sender.Email.Equals(address, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            From = existing;
            return true;
        }

        var added = new ComposerSender(_from.AccountId, _from.AccountName, name ?? _from.Name, address, IsAlias: true);
        _senders.Add(added);
        From = added;
        return true;
    }

    /// <summary>Reopens a message that was queued and taken back (undo send): the same recipients, subject, body and files.</summary>
    public void Restore(OutgoingDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (_senders.FirstOrDefault(sender => sender.Id == draft.From.Id) is { } sender)
        {
            From = sender;
        }

        To = draft.To;
        Cc = draft.Cc;
        Bcc = draft.Bcc;
        ShowsCc = draft.Cc.Count > 0;
        ShowsBcc = draft.Bcc.Count > 0;
        Subject = draft.Subject;
        BodyHtml = draft.Html;
        BodyIsEmpty = draft.PlainText.Trim().Length == 0;
        _attachments.Clear();
        _attachments.AddRange(draft.Attachments);
        SelectedSignatureId = draft.SignatureId;
        _signatureIsAutomatic = false;
        Schedule = null;
        IsSending = false;
        IsRestored = true;
        SetDraftState(DraftState.Unsaved);
        Raise(string.Empty);
    }

    public void DraftSaved(DateTimeOffset at) => SetDraftState(DraftState.Saved(at));

    public void DraftSaveFailed() => SetDraftState(DraftState.Failed);

    /// <summary>"Draft saved just now" in the panel, "Draft saved" in the window; empty while nothing was saved.</summary>
    public string DraftStatusText(bool shortText = false) => _draftState.Kind switch
    {
        DraftStateKind.Unsaved => string.Empty,
        DraftStateKind.Saving => "Saving…",
        DraftStateKind.Failed => "Couldn’t save the draft",
        _ => shortText || (Now - (_draftState.SavedAt ?? Now)).TotalSeconds > 60 ? "Draft saved" : "Draft saved just now",
    };

    /// <summary>Nothing worth keeping: no recipient, subject, text or attachment.</summary>
    public bool IsBlank =>
        _to.Count == 0 && _cc.Count == 0 && _bcc.Count == 0 && _subject.Length == 0 && BodyIsEmpty && _attachments.Count == 0;

    /// <summary>The row that goes on top of the thread list while the message is open.</summary>
    public ThreadRowDraft DraftRow(string snippet = "") => new(
        new ThreadKey(_from.AccountId, "draft-" + Id.ToString("D").ToUpperInvariant()),
        _to.Count > 0 ? "To " + _to[0].DisplayName() : "New message",
        _subject.Length == 0 ? "(no subject)" : _subject,
        snippet,
        Now,
        _attachments.Count > 0);

    // MARK: AI

    public void AiDidStart()
    {
        IsAiWriting = true;
        Raise(string.Empty);
    }

    public void AiDidFinish()
    {
        IsAiWriting = false;
        Raise(string.Empty);
    }

    private void Edit(ref IReadOnlyList<EmailAddress> field, IReadOnlyList<EmailAddress> value)
    {
        ArgumentNullException.ThrowIfNull(value);
        field = value;
        MarkEdited();
        Raise(string.Empty);
    }

    private void SetDraftState(DraftState state)
    {
        _draftState = state;
        Raise(string.Empty);
    }

    private void MarkEdited()
    {
        if (_draftState.Kind is DraftStateKind.Saved or DraftStateKind.Failed)
        {
            _draftState = DraftState.Unsaved;
        }
    }
}

/// <summary>"Send Later" with a time closer than a minute.</summary>
public sealed class ScheduleTooSoonException : InvalidOperationException
{
    public ScheduleTooSoonException()
        : base("The time is too soon to schedule.")
    {
    }
}

/// <summary>The row that goes on top of the thread list while a message is open (the list builds the real row from it).</summary>
public sealed record ThreadRowDraft(ThreadKey Key, string SenderName, string Subject, string Snippet, DateTimeOffset Date, bool HasAttachment)
{
    public static bool IsDraft => true;
}
