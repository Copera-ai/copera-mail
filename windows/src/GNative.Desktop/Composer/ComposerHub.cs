using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Core.Web;
using GNative.Desktop.Reader;
using GNative.Desktop.ViewModels;

namespace GNative.Desktop.Composer;

/// <summary>A message the composer shows in the app's toast area (the window shell implements it).</summary>
public sealed record ComposerToast(string Message, AccountId? Account = null, string? ActionTitle = null, TimeSpan? Duration = null, ComposerToastKind Kind = ComposerToastKind.Info);

public enum ComposerToastKind
{
    Info,
    Undoable,
    Failure,
    Sending,
    Sent,
}

public interface IComposerToasts
{
    void Show(ComposerToast toast, Action? action = null);
}

/// <summary>The people the recipient fields suggest (the engine's contacts store implements it).</summary>
public interface IComposerContacts : IContactSuggesting
{
}

/// <summary>What the AI Home shows while the user describes a message.</summary>
public sealed class AiHomeModel : ObservableObject
{
    private string _prompt = string.Empty;
    private bool _writing;
    private bool _failed;

    public string Prompt
    {
        get => _prompt;
        set => Set(ref _prompt, value);
    }

    public bool IsWriting
    {
        get => _writing;
        set => Set(ref _writing, value);
    }

    public bool Failed
    {
        get => _failed;
        set => Set(ref _failed, value);
    }

    public AiAvailability Availability { get; set; } = AiAvailability.Ready;

    public AiSenderPick? Pick { get; set; }

    public ComposerSender? SenderOverride { get; set; }

    /// <summary>Tells the view that several properties changed.</summary>
    public void Notify() => Raise(string.Empty);

    public bool CanSubmit => _prompt.Trim().Length > 0 && !_writing;
}

/// <summary>
/// Opens and closes composers (the right-hand panel, own windows and the AI Home) and runs Send with its undo window and toasts
/// (ported from ComposerHub.swift). Everything the composer asks of the domain leaves as a typed <see cref="ComposerIntent"/>.
/// </summary>
public sealed partial class ComposerHub : ObservableObject, IDisposable
{
    private readonly Func<DateTimeOffset> _clock;
    private readonly Dictionary<Guid, ComposerSession> _sessions = [];
    private readonly Dictionary<long, SendTicket> _tickets = [];
    private readonly Func<ComposerModel, ComposerSession> _sessionFactory;
    private readonly List<ComposerSender> _senders = [];
    private IAiComposeService _ai;
    private ComposerSendFlow? _flow;
    private IComposerBackend? _backend;
    private CancellationTokenSource? _homeRun;
    private ComposerModel? _panel;
    private AiHomeModel? _aiHome;

    public ComposerHub(
        IComposerToasts toasts,
        IAiComposeService ai,
        Func<ComposerModel, ComposerSession> sessionFactory,
        Func<DateTimeOffset>? clock = null,
        TimeZoneInfo? zone = null)
    {
        ArgumentNullException.ThrowIfNull(toasts);
        ArgumentNullException.ThrowIfNull(ai);
        ArgumentNullException.ThrowIfNull(sessionFactory);
        Toasts = toasts;
        _ai = ai;
        _sessionFactory = sessionFactory;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        Zone = zone ?? TimeZoneInfo.Local;
    }

    public void Dispose()
    {
        _homeRun?.Cancel();
        _homeRun?.Dispose();
        foreach (var session in _sessions.Values)
        {
            session.Dispose();
        }

        _sessions.Clear();
    }

    public IComposerToasts Toasts { get; }

    public TimeZoneInfo Zone { get; }

    public IReadOnlyList<ComposerSender> Senders => _senders;

    public IReadOnlyDictionary<AccountId, IReadOnlyList<ComposerSignature>> Signatures { get; set; } = new Dictionary<AccountId, IReadOnlyList<ComposerSignature>>();

    public IReadOnlyDictionary<AccountId, string> DefaultSignatures { get; set; } = new Dictionary<AccountId, string>();

    public IReadOnlyList<ComposerTemplate> Templates { get; set; } = [];

    /// <summary>The account a new message is written from by default (the selected one in the window).</summary>
    public AccountId? PreferredAccount { get; set; }

    /// <summary>Everything the composer asks of the domain, as typed intents (the host also listens here).</summary>
    public Action<ComposerIntent> IntentSink { get; set; } = static _ => { };

    public ComposerModel? Panel
    {
        get => _panel;
        private set
        {
            _panel = value;
            Raise(nameof(Panel));
        }
    }

    public AiHomeModel? AiHome => _aiHome;

    public Dictionary<Guid, ComposerModel> Windows { get; } = [];

    /// <summary>The message the panel or a window holds, for the thread list.</summary>
    public IEnumerable<ComposerModel> Open => Windows.Values.Concat(_panel is null ? [] : [_panel]);

    /// <summary>The queue, the undo window and the library: set by the host once the engine is up.</summary>
    public void Attach(IComposerBackend backend, IAiComposeService ai, Func<TimeSpan> undoDelay)
    {
        ArgumentNullException.ThrowIfNull(backend);
        ArgumentNullException.ThrowIfNull(ai);
        ArgumentNullException.ThrowIfNull(undoDelay);
        _backend = backend;
        _ai = ai;
        _flow = new ComposerSendFlow(backend, undoDelay);
    }

    public void SetSenders(IEnumerable<ComposerSender> senders)
    {
        ArgumentNullException.ThrowIfNull(senders);
        _senders.Clear();
        _senders.AddRange(senders);
        Raise(nameof(Senders));
    }

    // MARK: Models and sessions

    public ComposerModel MakeModel(
        ComposerMode mode = ComposerMode.New,
        ReplySource? source = null,
        ComposerSender? preferred = null,
        IReadOnlyList<EmailAddress>? to = null,
        string? bodyHtml = null)
    {
        // Before the accounts load there is nobody to send from; a placeholder keeps the model valid.
        IReadOnlyList<ComposerSender> senders = _senders.Count == 0
            ? [new ComposerSender(new AccountId("none"), "Account", string.Empty, "me@example.invalid")]
            : _senders;
        var preferredSender = preferred ?? senders.FirstOrDefault(sender => PreferredAccount is { } account && sender.AccountId == account && !sender.IsAlias);
        var model = new ComposerModel(senders, mode, source, preferredSender, Signatures, DefaultSignatures, Templates, to, Zone, _clock);
        if (bodyHtml is not null)
        {
            model.BodyHtml = bodyHtml;
        }

        model.OnIntent = intent => Handle(intent, model);
        return model;
    }

    public ComposerSession SessionFor(ComposerModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (_sessions.TryGetValue(model.Id, out var existing))
        {
            return existing;
        }

        var session = _sessionFactory(model);
        _sessions[model.Id] = session;
        return session;
    }

    public void Release(ComposerModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (_sessions.Remove(model.Id, out var session))
        {
            session.Dispose();
        }
    }

    // MARK: Open and close

    /// <summary>New message in the right pane.</summary>
    public void Compose(IReadOnlyList<EmailAddress>? to = null)
    {
        CloseAiHome();
        if (_panel is { } old)
        {
            Release(old);
        }

        Panel = MakeModel(to: to);
    }

    public void Compose(ComposerMode mode, ReplySource source, string? body = null)
    {
        ArgumentNullException.ThrowIfNull(source);
        CloseAiHome();
        if (_panel is { } old)
        {
            Release(old);
        }

        var model = MakeModel(mode, source);
        if (!string.IsNullOrEmpty(body))
        {
            model.BodyHtml = Paragraphs(body) + model.BodyHtml;
        }

        Panel = model;
    }

    /// <summary>A model for an own window (Ctrl+Shift+N or a pop-out of a reply). The caller opens the window with the model.</summary>
    public ComposerModel NewWindowModel(ComposerMode mode = ComposerMode.New, ReplySource? source = null, string? body = null)
    {
        var model = MakeModel(mode, source);
        if (!string.IsNullOrEmpty(body))
        {
            model.BodyHtml = Paragraphs(body) + model.BodyHtml;
        }

        Windows[model.Id] = model;
        Raise(nameof(Windows));
        return model;
    }

    /// <summary>Moves the panel message into its own window.</summary>
    public void PopOut(ComposerModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (_panel?.Id == model.Id)
        {
            Panel = null;
        }

        Windows[model.Id] = model;
        Raise(nameof(Windows));
    }

    public void ClosePanel(bool discard)
    {
        if (_panel is not { } panel)
        {
            return;
        }

        if (discard)
        {
            Discard(panel);
            return;
        }

        if (panel.IsBlank)
        {
            Handle(new ComposerIntent.Discard(panel.Id), panel);
        }

        Release(panel);
        Panel = null;
    }

    /// <summary>Takes the message off the screen (panel or window) without discarding it.</summary>
    public void Detach(ComposerModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        if (_panel?.Id == model.Id)
        {
            Panel = null;
        }

        if (Windows.Remove(model.Id))
        {
            Raise(nameof(Windows));
        }
    }

    public void CloseWindow(Guid id)
    {
        if (!Windows.Remove(id, out var model))
        {
            return;
        }

        Release(model);
        Raise(nameof(Windows));
    }

    // MARK: Discard

    /// <summary>
    /// Discard Draft (the trash button, Ctrl+Shift+D): the composer closes, the Gmail draft is deleted and a toast offers Undo,
    /// which brings the message back as it was (and saves it again).
    /// </summary>
    public async Task DiscardAsync(ComposerModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        _sessions.TryGetValue(model.Id, out var session);
        Detach(model);
        if (model.IsBlank || session is null)
        {
            Release(model);
            Handle(new ComposerIntent.Discard(model.Id), model);
            return;
        }

        session.Stop();
        var html = await session.Editor.HtmlAsync().ConfigureAwait(true);
        var text = await session.Editor.PlainTextAsync().ConfigureAwait(true);
        var draft = model.Snapshot(html, text);
        Release(model);
        Handle(new ComposerIntent.Discard(model.Id), model);
        Toasts.Show(
            new ComposerToast("Draft discarded", model.AccountId, "Undo", TimeSpan.FromSeconds(8), ComposerToastKind.Undoable),
            () =>
            {
                Reopen(model, draft);
                Handle(new ComposerIntent.SaveDraft(draft), model);
            });
    }

    public void Discard(ComposerModel model) => _ = DiscardAsync(model);

    // MARK: AI Home

    public void OpenAiHome()
    {
        if (_panel is { IsBlank: false })
        {
            return;
        }

        if (_panel is { } panel)
        {
            Release(panel);
            Panel = null;
        }

        var home = new AiHomeModel();
        _aiHome = home;
        Raise(nameof(AiHome));
        _ = SetAvailabilityAsync(home);
    }

    private async Task SetAvailabilityAsync(AiHomeModel home)
    {
        home.Availability = await _ai.AvailabilityAsync().ConfigureAwait(true);
        home.Notify();
    }

    public void CloseAiHome()
    {
        _homeRun?.Cancel();
        if (_aiHome is not null)
        {
            _aiHome = null;
            Raise(nameof(AiHome));
        }
    }

    /// <summary>The chip "From Nodo, picked for Tomás" follows what the user types.</summary>
    public async Task PromptChangedAsync(CancellationToken cancellationToken = default)
    {
        if (_aiHome is not { } home || home.SenderOverride is not null)
        {
            return;
        }

        var prompt = home.Prompt;
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        home.Pick = prompt.Length == 0 ? null : await _ai.PickSenderAsync(prompt, [.. _senders.Where(sender => !sender.IsAlias)], cancellationToken).ConfigureAwait(true);
        home.Notify();
    }

    public void ChooseSender(ComposerSender sender)
    {
        ArgumentNullException.ThrowIfNull(sender);
        if (_aiHome is not { } home)
        {
            return;
        }

        home.SenderOverride = sender;
        home.Pick = new AiSenderPick(sender, home.Pick?.RecipientName);
        home.Notify();
    }

    /// <summary>The user submitted the AI Home: write the draft, then open it in the panel. <paramref name="recipient"/> resolves a named person.</summary>
    public async Task SubmitAiHomeAsync(Func<string, Task<EmailAddress?>>? recipient = null)
    {
        if (_aiHome is not { CanSubmit: true } home)
        {
            return;
        }

        _homeRun?.Cancel();
        _homeRun?.Dispose();
        var source = _homeRun = new CancellationTokenSource();
        var token = source.Token;
        home.IsWriting = true;
        home.Failed = false;
        if (await _ai.AvailabilityAsync(token).ConfigureAwait(true) == AiAvailability.NotConfigured)
        {
            home.Availability = AiAvailability.NotConfigured;
            home.IsWriting = false;
            return;
        }

        var candidates = _senders.Where(sender => !sender.IsAlias).ToList();
        var pick = home.SenderOverride is { } chosen
            ? new AiSenderPick(chosen, home.Pick?.RecipientName)
            : await _ai.PickSenderAsync(home.Prompt, candidates, token).ConfigureAwait(true);
        home.Pick = pick;
        EmailAddress? person = pick?.RecipientName is { } name && recipient is not null ? await recipient(name).ConfigureAwait(true) : null;
        var request = new AiDraftRequest(home.Prompt)
        {
            Recipients = person is null ? [] : [person],
            SenderName = pick?.Sender.Name ?? _senders.FirstOrDefault()?.Name ?? string.Empty,
        };
        var text = new System.Text.StringBuilder();
        try
        {
            await foreach (var chunk in _ai.DraftAsync(request, token).WithCancellation(token).ConfigureAwait(true))
            {
                text.Append(chunk);
            }
        }
        catch (OperationCanceledException)
        {
            home.IsWriting = false;
            return;
        }
        catch (AiComposeException)
        {
            home.IsWriting = false;
            home.Failed = true;
            return;
        }

        if (token.IsCancellationRequested)
        {
            home.IsWriting = false;
            return;
        }

        var model = MakeModel(ComposerMode.New, null, pick?.Sender, person is null ? null : [person], Paragraphs(text.ToString()));
        _aiHome = null;
        Raise(nameof(AiHome));
        Panel = model;
    }

    public void StopAiHome()
    {
        _homeRun?.Cancel();
        if (_aiHome is not null)
        {
            _aiHome.IsWriting = false;
        }
    }

    /// <summary>Plain text as editor HTML: one <c>div</c> per line.</summary>
    public static string Paragraphs(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return string.Concat(text.Split('\n').Select(line => line.Length == 0 ? "<div><br></div>" : $"<div>{ComposerReply.Escape(line.TrimEnd('\r'))}</div>"));
    }
}

/// <summary>How the outbox reports a queued message.</summary>
public enum SendPhase
{
    Pending,
    Sending,
    Waiting,
    Sent,
    Failed,
    Cancelled,
}
