using GNative.Core.Mail;
using GNative.Core.Web;
using GNative.Desktop.ViewModels;

namespace GNative.Desktop.Reader;

/// <summary>Where the reader gets a conversation from. The data phase implements it over the store; fixtures implement it today.</summary>
public interface IConversationProvider
{
    Task<ConversationContent> GetConversationAsync(ThreadKey key, CancellationToken cancellationToken);
}

/// <summary>
/// A provider that returns what is local at once and completes the conversation in the background raises this when the completed content
/// is ready (the reader swaps it in place, keeping its scroll and which messages are open). It may be raised on any thread.
/// </summary>
public interface IConversationRefreshSource
{
    event Action<ConversationContent>? ContentRefreshed;
}

/// <summary>Finds text in the rendered body of one message (the page does it inside the message frame).</summary>
public interface IBodyFinder
{
    Task<bool> FindAsync(string messageId, string text, bool backwards, bool wraps);
}

/// <summary>Senders whose remote images load without asking, kept between launches.</summary>
public interface ITrustedSenderStore
{
    IReadOnlyCollection<string> Load();

    void Save(IReadOnlyCollection<string> senders);
}

public sealed class MemoryTrustedSenderStore : ITrustedSenderStore
{
    private List<string> _senders = [];

    public IReadOnlyCollection<string> Load() => _senders;

    public void Save(IReadOnlyCollection<string> senders) => _senders = [.. senders];
}

/// <summary>The Reading preferences the reader depends on (Settings > Reading and Privacy). Hosts replace the default.</summary>
public sealed record ReadingOptions(bool PreventRemoteImages = false, bool ShowTrackerCount = true, bool PreventTracking = true);

public abstract record ConversationPhase
{
    private ConversationPhase()
    {
    }

    public sealed record None : ConversationPhase;

    public sealed record Loading(ThreadKey Key) : ConversationPhase;

    public sealed record Failed(ThreadKey Key) : ConversationPhase;

    public sealed record Loaded(ConversationContent Content) : ConversationPhase;
}

/// <summary>What happened to the reply the user is writing.</summary>
public enum ReplyProgress
{
    Editing,
    Sending,
    Failed,
}

/// <summary>The AI summary card ("Summarize" in the more menu).</summary>
public abstract record SummaryState
{
    private SummaryState()
    {
    }

    public sealed record None : SummaryState;

    public sealed record Loading : SummaryState;

    public sealed record Text(string Value) : SummaryState;

    public sealed record Failed : SummaryState;

    public sealed record NeedsSetup : SummaryState;
}

/// <summary>
/// Presentation state of the conversation reader (ported from ConversationViewModel.swift). It knows nothing about the store or
/// the web view: it loads a <see cref="ConversationContent"/> and reports what the user does as typed
/// <see cref="ConversationIntent"/>s.
/// </summary>
public sealed partial class ConversationViewModel : ObservableObject, IDisposable
{
    /// <summary>The key of the preference the Mac keeps the trusted senders under (kept for parity).</summary>
    public const string TrustedSendersKey = "gn.pref.remote-image-senders";

    private const double ZoomStep = 0.1;

    private readonly IConversationProvider _provider;
    private readonly ITrustedSenderStore _trustedStore;
    private readonly TimeProvider _clock;
    private readonly Dictionary<ThreadKey, string> _drafts = [];
    private readonly HashSet<string> _open = [];
    private readonly HashSet<string> _detailsOpen = [];
    private readonly HashSet<string> _imagesLoaded = [];
    private readonly HashSet<string> _quoteOpen = [];
    private readonly HashSet<string> _trustedSenders;
    private readonly Dictionary<string, MessageDarkMode> _lookOverrides = [];
    private readonly HashSet<string> _paperMessages = [];
    private readonly HashSet<string> _bodies = [];
    private CancellationTokenSource? _loadCancel;
    private ConversationPhase _phase = new ConversationPhase.None();
    private ThreadKey? _currentKey;
    private bool _showEarlier;
    private bool _isOffline;
    private IReadOnlyList<string>? _aiSuggestions;
    private SummaryState _summary = new SummaryState.None();
    private string _replyText = string.Empty;
    private ReplyProgress _progress = ReplyProgress.Editing;
    private bool _isReplyFocused;
    private bool _replyAll;
    private AccountId? _fromAccount;
    private string? _fromAddress;
    private bool _isFinding;
    private string _findText = string.Empty;
    private bool _findMiss;
    private int _findCursor;
    private double _userZoom = 1;
    private double _baseZoom = 1;
    private MessageDarkMode _darkMode = MessageDarkMode.Automatic;
    private ConversationIntent? _lastIntent;
    private ConversationContent? _pendingRefresh;
    private readonly SynchronizationContext? _context = SynchronizationContext.Current;

    public ConversationViewModel(
        IConversationProvider provider,
        TimeZoneInfo? zone = null,
        TimeProvider? clock = null,
        ITrustedSenderStore? trustedSenders = null)
    {
        ArgumentNullException.ThrowIfNull(provider);
        _provider = provider;
        Zone = zone ?? TimeZoneInfo.Local;
        _clock = clock ?? TimeProvider.System;
        _trustedStore = trustedSenders ?? new MemoryTrustedSenderStore();
        _trustedSenders = [.. _trustedStore.Load()];
        if (provider is IConversationRefreshSource source)
        {
            source.ContentRefreshed += OnContentRefreshed;
        }
    }

    public TimeZoneInfo Zone { get; }

    public DateTimeOffset Now => _clock.GetUtcNow();

    /// <summary>The host (main window, message window) handles intents here.</summary>
    public Action<ConversationIntent> OnIntent { get; set; } = static _ => { };

    /// <summary>Settings > Reading, read when a message is shown so a change applies to the next one. Hosts and tests may replace it.</summary>
    public Func<ReadingOptions> ReadingPreferences { get; set; } = static () => new ReadingOptions();

    /// <summary>Produces the suggestions (or "More ideas": the previous ones are passed). The host sets it when AI is set up.</summary>
    public Func<ConversationContent, IReadOnlyList<string>, Task<IReadOnlyList<string>>>? SuggestionLoader { get; set; }

    /// <summary>The load that is running (tests and captures await it).</summary>
    public Task LoadTask { get; private set; } = Task.CompletedTask;

    /// <summary>The suggestions request that is running.</summary>
    public Task SuggestionsTask { get; private set; } = Task.CompletedTask;

    public ConversationPhase Phase
    {
        get => _phase;
        private set
        {
            _phase = value;
            RaiseAll();
        }
    }

    public ThreadKey? CurrentKey => _currentKey;

    public ConversationContent? Content => (_phase as ConversationPhase.Loaded)?.Content;

    /// <summary>Messages open as cards.</summary>
    public IReadOnlySet<string> Open => _open;

    /// <summary>"Show N earlier messages" was used.</summary>
    public bool ShowEarlier => _showEarlier;

    /// <summary>Messages whose recipients line is expanded ("to me").</summary>
    public IReadOnlySet<string> DetailsOpen => _detailsOpen;

    /// <summary>Messages for which the user chose "Load images".</summary>
    public IReadOnlySet<string> ImagesLoaded => _imagesLoaded;

    /// <summary>Messages whose quoted text is expanded.</summary>
    public IReadOnlySet<string> QuoteOpen => _quoteOpen;

    public IReadOnlySet<string> TrustedSenders => _trustedSenders;

    public bool IsOffline
    {
        get => _isOffline;
        set
        {
            if (Set(ref _isOffline, value))
            {
                RaiseAll();
            }
        }
    }

    public IReadOnlyList<string> Suggestions => _aiSuggestions ?? Content?.Suggestions ?? [];

    public SummaryState Summary => _summary;

    public ConversationIntent? LastIntent => _lastIntent;

    public ReplyProgress Progress => _progress;

    public string ReplyText
    {
        get => _replyText;
        set
        {
            if (_replyText == value)
            {
                return;
            }

            _replyText = value;
            if (_currentKey is { } key)
            {
                _drafts[key] = value;
            }

            if (_progress == ReplyProgress.Failed)
            {
                _progress = ReplyProgress.Editing;
            }

            RaiseAll();
        }
    }

    public bool IsReplyFocused
    {
        get => _isReplyFocused;
        set
        {
            if (Set(ref _isReplyFocused, value))
            {
                RaiseAll();
            }
        }
    }

    public bool ReplyAllSelected
    {
        get => _replyAll;
        set
        {
            if (Set(ref _replyAll, value))
            {
                RaiseAll();
            }
        }
    }

    /// <summary>The account the reply is sent from (the thread's own by default).</summary>
    public AccountId? FromAccount
    {
        get => _fromAccount;
        set => SelectFrom(value, null);
    }

    /// <summary>The alias the reply is sent from (an address of <see cref="FromAccount"/>); null is the account's own address.</summary>
    public string? FromAddress => _fromAddress;

    /// <summary>Picks the sender of the reply: an account, and optionally one of its aliases.</summary>
    public void SelectFrom(AccountId? account, string? address)
    {
        var changed = Set(ref _fromAccount, account);
        if (!string.Equals(_fromAddress, address, StringComparison.OrdinalIgnoreCase))
        {
            _fromAddress = address;
            changed = true;
        }

        if (changed)
        {
            RaiseAll();
        }
    }

    public bool IsFinding => _isFinding;

    public string FindText
    {
        get => _findText;
        set => Set(ref _findText, value);
    }

    public bool FindMiss => _findMiss;

    /// <summary>Settings > Appearance > Text Size, multiplied by the user's own zoom (Ctrl+plus, Ctrl+minus).</summary>
    public double BaseZoom
    {
        get => _baseZoom;
        set
        {
            if (Set(ref _baseZoom, value))
            {
                RaiseAll();
            }
        }
    }

    public double Zoom => _userZoom * _baseZoom;

    /// <summary>Settings > Reading and Privacy > "Message appearance in Dark Mode" (the host sets it).</summary>
    public MessageDarkMode DarkMode
    {
        get => _darkMode;
        set
        {
            if (Set(ref _darkMode, value))
            {
                RaiseAll();
            }
        }
    }

    public IReadOnlyList<ConversationEntry> Entries =>
        Content is { } content ? ConversationLayout.Entries(content.Messages, _open, _showEarlier, Zone) : [];

    public bool IsNewDraft => Content is { } content && ConversationLayout.IsNewDraft(content.Messages);

    public ReplyState ReplyState => _progress switch
    {
        ReplyProgress.Sending => ReplyState.Sending,
        ReplyProgress.Failed => ReplyState.Failed,
        _ when _isOffline && _replyText.Length > 0 => ReplyState.QueuedOffline,
        _ when _replyText.Length > 0 || _isReplyFocused => ReplyState.InProgress,
        _ => ReplyState.Idle,
    };

    public MessageDarkMode DarkModeFor(string messageId) => _lookOverrides.TryGetValue(messageId, out var mode) ? mode : _darkMode;

    public bool IsOnPaper(string messageId) => _paperMessages.Contains(messageId);

    public void SetPaper(bool paper, string messageId)
    {
        var changed = paper ? _paperMessages.Add(messageId) : _paperMessages.Remove(messageId);
        if (changed)
        {
            RaiseAll();
        }
    }

    /// <summary>More menu > View in Light / View in Dark: flips what the message shows now.</summary>
    public void ToggleLook(string messageId)
    {
        _lookOverrides[messageId] = IsOnPaper(messageId) ? MessageDarkMode.Automatic : MessageDarkMode.AlwaysLight;
        RaiseAll();
    }

    /// <summary>View > Show with Light Background: flips every open message.</summary>
    public void ToggleLightBackground()
    {
        foreach (var id in (Content?.Messages.Select(message => message.Id) ?? []).Where(_open.Contains).ToList())
        {
            ToggleLook(id);
        }
    }

    public ConversationMessage? Message(string id) => Content?.Messages.FirstOrDefault(message => message.Id == id);

    // MARK: Loading

    /// <summary>Shows a conversation (or nothing). Loading runs in the background; <see cref="LoadTask"/> is that load.</summary>
    public void Show(ThreadKey? key)
    {
        if (key is { } same && same == _currentKey && _phase is not ConversationPhase.None)
        {
            // Already showing (or still loading) this conversation: a new list row for it (its unread flag changed) must not cancel the
            // load that is running, or the reader would stay on "Loading conversation…" for good.
            return;
        }

        _loadCancel?.Cancel();
        if (key is not { } wanted)
        {
            _currentKey = null;
            Phase = new ConversationPhase.None();
            LoadTask = Task.CompletedTask;
            return;
        }

        _loadCancel = new CancellationTokenSource();
        LoadTask = LoadAsync(wanted, _loadCancel.Token);
    }

    /// <summary>Loads and waits ("Try again" and captures use it).</summary>
    public async Task LoadAsync(ThreadKey key, CancellationToken cancellationToken = default)
    {
        _currentKey = key;
        _pendingRefresh = null;
        ResetViewState();
        _replyText = _drafts.GetValueOrDefault(key, string.Empty);
        Phase = new ConversationPhase.Loading(key);
        try
        {
            var content = await _provider.GetConversationAsync(key, cancellationToken);
            if (cancellationToken.IsCancellationRequested || _currentKey != key)
            {
                return;
            }

            _open.Clear();
            foreach (var id in ConversationLayout.InitiallyOpen(content.Messages))
            {
                _open.Add(id);
            }

            _fromAccount = key.Account;
            _fromAddress = null;
            _aiSuggestions = null;
            _summary = new SummaryState.None();
            Phase = new ConversationPhase.Loaded(content);
            RefreshSuggestions();
            if (_pendingRefresh is { } early && early.Key == key)
            {
                // The background completion landed before the first content was shown.
                _pendingRefresh = null;
                Refresh(early);
            }
        }
        catch (OperationCanceledException)
        {
            // A newer Show() replaced this load.
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            if (!cancellationToken.IsCancellationRequested && _currentKey == key)
            {
                Phase = new ConversationPhase.Failed(key);
            }
        }
    }

    private void OnContentRefreshed(ConversationContent content)
    {
        if (_context is { } context)
        {
            context.Post(_ => Refresh(content), null);
        }
        else
        {
            Refresh(content);
        }
    }

    /// <summary>
    /// Swaps in the completed content of the conversation on screen (bodies and previews that arrived after the first paint) without
    /// resetting anything the user did: open messages, quotes, details, the reply box and the scroll all stay.
    /// </summary>
    public void Refresh(ConversationContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (_currentKey != content.Key)
        {
            return;
        }

        if (_phase is ConversationPhase.Loaded loaded)
        {
            Phase = new ConversationPhase.Loaded(content with { Suggestions = loaded.Content.Suggestions });
        }
        else if (_phase is ConversationPhase.Loading)
        {
            _pendingRefresh = content;
        }
    }

    public void RetryLoad()
    {
        if (_currentKey is not { } key)
        {
            return;
        }

        Perform(new ConversationIntent.RetryLoad(key));
        _loadCancel?.Cancel();
        _loadCancel = new CancellationTokenSource();
        LoadTask = LoadAsync(key, _loadCancel.Token);
    }

    private void ResetViewState()
    {
        _bodies.Clear();
        _open.Clear();
        _showEarlier = false;
        _detailsOpen.Clear();
        _imagesLoaded.Clear();
        _quoteOpen.Clear();
        _progress = ReplyProgress.Editing;
        _isReplyFocused = false;
        _replyAll = false;
        _isFinding = false;
        _findText = string.Empty;
        _findMiss = false;
        _findCursor = 0;
    }

    // MARK: Rows

    /// <summary>A reply draft of mine was clicked: its text goes into the reply box, which takes the focus.</summary>
    public void OpenDraft(string id)
    {
        if (Message(id) is not { IsDraft: true } message)
        {
            return;
        }

        if (_replyText.Length == 0)
        {
            ReplyText = message.Snippet.Trim();
        }

        IsReplyFocused = true;
    }

    public void ToggleOpen(string id)
    {
        if (!_open.Remove(id))
        {
            _open.Add(id);
        }

        RaiseAll();
    }

    public void ToggleDetails(string id)
    {
        if (!_detailsOpen.Remove(id))
        {
            _detailsOpen.Add(id);
        }

        RaiseAll();
    }

    /// <summary>Unfolds the earlier messages in place; the user then opens whichever one they want.</summary>
    public void ExpandEarlier()
    {
        _showEarlier = true;
        RaiseAll();
    }

    public void ToggleQuote(string id)
    {
        if (!_quoteOpen.Remove(id))
        {
            _quoteOpen.Add(id);
        }

        RaiseAll();
    }

    // MARK: Remote content

    /// <summary>"Load images" (also "Always load from this sender": the choice is kept between launches).</summary>
    public void LoadImages(string id)
    {
        _imagesLoaded.Add(id);
        if (Message(id) is { } message && message.Sender.Email.Length > 0 && !message.Sender.IsMe)
        {
            _trustedSenders.Add(message.Sender.Email.ToLowerInvariant());
            _trustedStore.Save([.. _trustedSenders.Order(StringComparer.Ordinal)]);
        }

        RaiseAll();
    }

    /// <summary>
    /// Remote images load unless the thread is in Spam or the user prevents them everywhere; "Load images" and trusted senders
    /// override either block.
    /// </summary>
    public RemoteContent RemoteContentFor(string id)
    {
        if (_imagesLoaded.Contains(id))
        {
            return RemoteContent.ImagesAllowed;
        }

        if (Message(id)?.Sender.Email.ToLowerInvariant() is { } sender && _trustedSenders.Contains(sender))
        {
            return RemoteContent.ImagesAllowed;
        }

        return Content is not { } content
            ? RemoteContent.Blocked
            : RemoteContentPolicy.Mode(content.LabelIds, content.Mailbox, ReadingPreferences().PreventRemoteImages);
    }

    // MARK: Suggestions, summary

    public void RefreshSuggestions(bool more = false)
    {
        if (Content is not { } content || SuggestionLoader is not { } loader)
        {
            return;
        }

        var previous = more ? Suggestions : [];
        var key = content.Key;
        SuggestionsTask = RunSuggestionsAsync(loader, content, previous, key);
    }

    private async Task RunSuggestionsAsync(
        Func<ConversationContent, IReadOnlyList<string>, Task<IReadOnlyList<string>>> loader,
        ConversationContent content,
        IReadOnlyList<string> previous,
        ThreadKey key)
    {
        var list = await loader(content, previous);
        if (_currentKey == key && list.Count > 0)
        {
            _aiSuggestions = list;
            RaiseAll();
        }
    }

    public void SetSummary(SummaryState state)
    {
        _summary = state;
        RaiseAll();
    }
}
