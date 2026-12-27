using System.ComponentModel;
using System.Text.Json;
using GNative.App.Theming;
using GNative.App.Web;
using GNative.Core.Mail;
using GNative.Core.Web;
using GNative.Desktop.Design;
using GNative.Desktop.Reader;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.Web.WebView2.Core;
using VirtualKey = Windows.System.VirtualKey;

namespace GNative.App.Reader;

/// <summary>
/// The conversation: one WebView2 for the whole thread (see the WIN-02 report) with a native find bar on top. The page is dumb: this
/// view builds its state (<see cref="ConversationPageBuilder"/>), sends it as JSON, and routes what the page posts
/// (<see cref="PageEvent"/>) to the view model. Each message is an <c>iframe</c> without scripts that the page loads from the
/// <c>x-gn://app</c> scheme; remote requests go through <see cref="RemoteRequestPolicy"/>.
/// </summary>
internal sealed class ConversationView : Grid, IBodyFinder
{
    private readonly ConversationViewModel _model;
    private readonly ConversationDocuments _documents = new();
    private readonly WebView2 _web = new();
    private readonly TextBox _find = new();
    private readonly Border _findBar = new();
    private readonly Microsoft.UI.Dispatching.DispatcherQueue _queue = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
    private readonly string _nonce = ConversationHostPage.NewNonce();
    private readonly string _hostHtml;
    private WebSurface? _surface;
    private bool _ready;
    private bool _pushQueued;
    private string? _last;
    private string? _pageReply;
    private ThreadKey? _key;
    private HashSet<string> _registered = [];

    public ConversationView(ConversationViewModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        _model = model;
        _hostHtml = ConversationHostPage.Html(_nonce);
        Router = new ConversationEventRouter(model)
        {
            OpenExternal = ExternalLauncher.Open,
            PageReady = () =>
            {
                _ready = true;
                _last = null;
                Push();
            },
        };
        Children.Add(_web);
        BuildFindBar();
        Children.Add(_findBar);
        _model.PropertyChanged += OnModelChanged;
        Loaded += async (_, _) => await InitializeAsync();
        ActualThemeChanged += (_, _) =>
        {
            ApplyBackground();
            Push();
        };
    }

    /// <summary>What the page asks of the app besides the model: previews, forwarded shortcuts, Settings for AI.</summary>
    public ConversationEventRouter Router { get; }

    /// <summary>The colour of the account whose conversation this is, and the accounts a reply can be sent from.</summary>
    public Func<AccountId, AccountTint> TintFor { get; set; } = static _ => new AccountTint("#5AA2FF", "#1F6FE0");

    public Func<IReadOnlyList<ReplyFromOption>> FromOptions { get; set; } = static () => [];

    private GnTheme Theme => ThemeResources.ThemeOf(ActualTheme);

    private async Task InitializeAsync()
    {
        if (_surface is not null)
        {
            return;
        }

        ApplyBackground();
        await _web.EnsureCoreWebView2Async(await WebEnvironment.GetAsync());
        var core = _web.CoreWebView2;
        _surface = WebSurface.Attach(core, new WebSurfaceOptions
        {
            Respond = Respond,
            RemotePolicy = RemotePolicy,
            OnLink = Decide,
        });
        core.WebMessageReceived += OnMessage;
        _surface.Navigate(HostUrl);
    }

    private static string HostUrl => $"{GNScheme.Name}://{GNScheme.Host}/t/0";

    private void ApplyBackground() => _web.DefaultBackgroundColor = ThemeResources.Color(GnToken.BgSurface, ActualTheme);

    private MessageResponse? Respond(string url)
    {
        if (GNScheme.Parse(url) is ThreadRoute)
        {
            var headers = new Dictionary<string, string>(ContentSecurity.CommonHeaders(), StringComparer.Ordinal)
            {
                ["Content-Type"] = "text/html; charset=utf-8",
                ["Content-Security-Policy"] = HostSecurity.HostPageCsp(_nonce),
            };
            return new MessageResponse(200, headers, System.Text.Encoding.UTF8.GetBytes(_hostHtml));
        }

        return _documents.Respond(url);
    }

    // The network rules follow what the open messages may load: images only when one of them was allowed, trackers always cut.
    private RemoteRequestPolicy? RemotePolicy()
    {
        var allowed = _model.Content?.Messages.Any(message => _model.Open.Contains(message.Id)
            && _model.RemoteContentFor(message.Id) == RemoteContent.ImagesAllowed) == true;
        return allowed ? new RemoteRequestPolicy(RemoteContent.ImagesAllowed) : null;
    }

    private void Decide(NavigationDecision decision)
    {
        switch (decision.Action)
        {
            case NavigationAction.OpenExternally when decision.Url is { } url:
                ExternalLauncher.Open(url);
                break;
            case NavigationAction.Mailto when decision.Url is { } mailto:
                _model.Perform(new ConversationIntent.ComposeTo(mailto));
                break;
            default:
                break;
        }
    }

    private void OnMessage(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        // Only our own page can post (the message frames have no script); anything else parses to nothing.
        var json = args.WebMessageAsJson;
        if (PageEvent.Parse(json) is not { } pageEvent)
        {
            return;
        }

        if (pageEvent is PageEvent.ReplyText text)
        {
            _pageReply = text.Text;
        }

        Router.Handle(pageEvent);
    }

    /// <summary>Draws the page again with what the host supplies now (the reply From choices changed).</summary>
    public void Refresh() => OnModelChanged(this, new PropertyChangedEventArgs(null));

    private void OnModelChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (_pushQueued)
        {
            return;
        }

        _pushQueued = true;
        _queue.TryEnqueue(DispatcherQueuePriority.Normal, () =>
        {
            _pushQueued = false;
            Push();
        });
    }

    private void Push()
    {
        SyncFindBar();
        if (!_ready || _web.CoreWebView2 is null)
        {
            return;
        }

        if (_model.CurrentKey != _key)
        {
            _key = _model.CurrentKey;
            _documents.Reset();
            _pageReply = null;
        }

        var tint = _model.Content is { } content ? TintFor(content.Key.Account) : TintFor(default);
        var state = ConversationPageBuilder.Build(_model, new PageContext(Theme, tint, FromOptions(), _documents), _pageReply);
        var open = state.Rows.Where(row => row.Doc is not null).Select(row => row.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var id in _registered.Except(open))
        {
            _model.ReleaseBody(id);
        }

        foreach (var id in open)
        {
            _model.RegisterBody(id);
        }

        _registered = open;
        var json = state.ToJson();
        if (json == _last)
        {
            return;
        }

        _last = json;
        _web.CoreWebView2.PostWebMessageAsJson(json);
    }

    // MARK: Find

    private void BuildFindBar()
    {
        _find.PlaceholderText = "Find in conversation";
        _find.Width = 240;
        _find.TextChanged += (_, _) => _model.FindText = _find.Text;
        _find.KeyDown += async (_, args) =>
        {
            if (args.Key == VirtualKey.Enter)
            {
                args.Handled = true;
                await _model.FindNextAsync(this, backwards: Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down));
            }
            else if (args.Key == VirtualKey.Escape)
            {
                args.Handled = true;
                _model.ToggleFind();
            }
        };
        var previous = FindButton("\uE70E", "Previous match", async () => await _model.FindNextAsync(this, backwards: true));
        var next = FindButton("\uE70D", "Next match", async () => await _model.FindNextAsync(this));
        var close = FindButton("\uE711", "Close", () =>
        {
            _model.ToggleFind();
            return Task.CompletedTask;
        });
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Padding = new Thickness(8) };
        panel.Children.Add(_find);
        panel.Children.Add(previous);
        panel.Children.Add(next);
        panel.Children.Add(close);
        _findBar.Child = panel;
        _findBar.HorizontalAlignment = HorizontalAlignment.Right;
        _findBar.VerticalAlignment = VerticalAlignment.Top;
        _findBar.Margin = new Thickness(0, 8, 24, 0);
        _findBar.CornerRadius = new CornerRadius(GnRadius.Control);
        _findBar.BorderThickness = new Thickness(1);
        _findBar.Visibility = Visibility.Collapsed;
        ActualThemeChanged += (_, _) => StyleFindBar();
        Loaded += (_, _) => StyleFindBar();
    }

    private Button FindButton(string glyph, string label, Func<Task> action)
    {
        var button = new Button
        {
            Content = new FontIcon { Glyph = glyph, FontSize = 12, FontFamily = new Microsoft.UI.Xaml.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets") },
            Padding = new Thickness(8, 6, 8, 6),
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, label);
        ToolTipService.SetToolTip(button, label);
        button.Click += async (_, _) => await action();
        return button;
    }

    private void StyleFindBar()
    {
        _findBar.Background = ThemeResources.Brush(GnToken.BgRaised, ActualTheme);
        _findBar.BorderBrush = ThemeResources.Brush(GnToken.Border, ActualTheme);
    }

    private void SyncFindBar()
    {
        var visible = _model.IsFinding;
        _findBar.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (visible && _find.Text != _model.FindText)
        {
            _find.Text = _model.FindText;
        }

        if (visible && FocusState == FocusState.Unfocused && _find.FocusState == FocusState.Unfocused)
        {
            _find.Focus(FocusState.Programmatic);
        }

        if (!visible && _web.CoreWebView2 is { } core)
        {
            _ = core.ExecuteScriptAsync("window.gn && window.gn.clearFind()");
        }
    }

    /// <summary>Looks for text in the frame of one message (the page does the searching inside the frame).</summary>
    public async Task<bool> FindAsync(string messageId, string text, bool backwards, bool wraps)
    {
        if (_web.CoreWebView2 is not { } core)
        {
            return false;
        }

        var script = $"window.gn.find({JsonSerializer.Serialize(messageId)}, {JsonSerializer.Serialize(text)}, {(backwards ? "true" : "false")}, {(wraps ? "true" : "false")})";
        return await core.ExecuteScriptAsync(script).AsTask() == "true";
    }

    /// <summary>The text selected in the open messages, for Copy.</summary>
    public async Task<string> SelectedTextAsync()
    {
        if (_web.CoreWebView2 is not { } core)
        {
            return string.Empty;
        }

        var json = await core.ExecuteScriptAsync("window.gn.selectedText()");
        return JsonSerializer.Deserialize<string>(json) ?? string.Empty;
    }

    /// <summary>Gives the focus to the reply box (the Reply command).</summary>
    public void FocusReply() => _ = _web.CoreWebView2?.ExecuteScriptAsync("window.gn && window.gn.focusReply()");

    /// <summary>For the self-test and the screenshots: what the page holds.</summary>
    public Task<string> ExecuteAsync(string script) => _web.CoreWebView2 is { } core ? core.ExecuteScriptAsync(script).AsTask() : Task.FromResult("null");

    public WebView2 Web => _web;
}
