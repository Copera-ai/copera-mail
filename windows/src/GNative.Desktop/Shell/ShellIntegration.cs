using GNative.Core.Mail;
using GNative.Core.Preferences;
using GNative.Desktop.Mail;

namespace GNative.Desktop.Shell;

/// <summary>What the shell needs from the main window and the services. The app implements it; tests use a fake.</summary>
public interface IShellHost
{
    /// <summary>True while one of the app's windows has the focus (the HUD stays away then).</summary>
    bool IsAppActive { get; }

    /// <summary>The rail accounts with their unread counts, in rail order.</summary>
    IReadOnlyList<RailAccount> Accounts { get; }

    string TintKeyOf(AccountId account);

    void ShowMainWindow();

    void OpenUrl(Uri address);

    /// <summary>Marks a conversation read (tapping Copy is an explicit read, whatever the "mark as read" delay says).</summary>
    void MarkThreadRead(ThreadKey key);

    /// <summary>Opens the composer, filled in from a <c>mailto:</c> link; an empty draft is a plain new message.</summary>
    void Compose(MailtoDraft draft);

    void CheckMail();

    void OpenSettings();

    void SelectAccount(AccountId account);

    void Quit();
}

/// <summary>
/// Everything that ties the app to the system and is not a window of its own (SystemIntegration.swift): the tray icon, the code HUD, the
/// recent codes, <c>mailto:</c> links and the focus filter. One instance per app run. UI thread only.
/// </summary>
public sealed class ShellIntegration : IDisposable
{
    private readonly IShellHost _host;
    private readonly IShellSettingsSource _settings;
    private readonly HudController _hud;
    private readonly CodeClipboard _clipboard;
    private readonly RecentCodes _recent = new();
    private readonly List<MailtoDraft> _waiting = [];
    private bool _composerReady;

    public ShellIntegration(IShellHost host, IShellSettingsSource settings, IHudPresenter hud, IClipboardPort clipboard, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(hud);
        ArgumentNullException.ThrowIfNull(clipboard);
        _host = host;
        _settings = settings;
        _hud = new HudController(hud, time);
        _clipboard = new CodeClipboard(clipboard, time);
    }

    public FocusFilterState Focus { get; private set; } = new();

    public ShellSettings Settings => _settings.Current;

    public int TotalUnread => _host.Accounts.Where(account => Focus.IsVisible(account.Id)).Sum(account => account.Unread);

    /// <summary>The tooltip of the tray icon: the count shows only with "Show unread count".</summary>
    public string TrayToolTip => TrayText.ToolTip(Settings.ShowUnreadInTray ? TotalUnread : 0);

    /// <summary>The number on the taskbar button; zero hides it.</summary>
    public int TaskbarBadge => Settings.ShowTaskbarBadge ? TotalUnread : 0;

    public IReadOnlyList<LoginCodeArrival> RecentCodes(DateTimeOffset now) => _recent.Current(now);

    // Codes

    /// <summary>A sign-in code or link arrived in new mail: remember it, copy it when asked, show the HUD while the app is in the background.</summary>
    public void OnLoginCode(LoginCodeArrival arrival)
    {
        ArgumentNullException.ThrowIfNull(arrival);
        if (!Focus.IsVisible(arrival.Account))
        {
            return;
        }

        _recent.Record(arrival);
        var settings = Settings;
        if (settings.CopyLoginCodeAutomatically && arrival.Kind is LoginCodeKind.Code code)
        {
            _clipboard.Copy(code.Value, settings.ClearClipboardAfterCode);
        }

        if (!settings.ShowLoginCodeHud || _host.IsAppActive)
        {
            return;
        }

        _hud.Show(ContentFor(arrival), settings.HudPosition, settings.HudOffset, action: () => Activate(arrival));
    }

    /// <summary>Records a code without showing the HUD (the screenshots of the tray menu list some).</summary>
    public void OnLoginCodeForDemo(LoginCodeArrival arrival)
    {
        ArgumentNullException.ThrowIfNull(arrival);
        _recent.Record(arrival);
    }

    public HudContent ContentFor(LoginCodeArrival arrival)
    {
        ArgumentNullException.ThrowIfNull(arrival);
        var account = _host.Accounts.FirstOrDefault(candidate => candidate.Id == arrival.Account);
        var source = account is null ? arrival.Sender : arrival.Sender + ", to " + account.Name;
        var tint = _host.TintKeyOf(arrival.Account);
        return arrival.Kind switch
        {
            LoginCodeKind.Link link => new HudContent
            {
                Kind = HudKind.Link,
                Source = source,
                TintKey = tint,
                Headline = TrayText.SignInLink,
                Link = link.Address,
                Glyph = HudGlyph.Document,
            },
            _ => new HudContent { Kind = HudKind.Code, Source = source, TintKey = tint, Headline = arrival.DisplayCode ?? string.Empty },
        };
    }

    /// <summary>"Sent late": a scheduled or queued message left later than planned (the PC was off or asleep).</summary>
    public void ShowSentLate(AccountId account)
    {
        var name = _host.Accounts.FirstOrDefault(candidate => candidate.Id == account)?.Name ?? string.Empty;
        var content = new HudContent
        {
            Kind = HudKind.Notice,
            Source = name.Length == 0 ? "Copera Mail" : "Copera Mail, to " + name,
            TintKey = _host.TintKeyOf(account),
            Headline = "Sent late",
            Detail = "A scheduled message went out later than planned because your PC was off or asleep.",
            Glyph = HudGlyph.Paperplane,
        };
        _hud.Show(content, Settings.HudPosition, Settings.HudOffset);
    }

    /// <summary>A plain notice card (a result the user should see even though no screen shows it yet).</summary>
    public void ShowNotice(string title, string text)
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(text);
        _hud.Show(
            new HudContent { Kind = HudKind.Notice, Source = "Copera Mail", Headline = title, Detail = text, Glyph = HudGlyph.Paperplane },
            Settings.HudPosition,
            Settings.HudOffset);
    }

    /// <summary>Copies a code or opens a link (the HUD button, a row of the tray menu).</summary>
    public void Activate(LoginCodeArrival arrival)
    {
        ArgumentNullException.ThrowIfNull(arrival);
        switch (arrival.Kind)
        {
            case LoginCodeKind.Code code:
                _clipboard.Copy(code.Value, Settings.ClearClipboardAfterCode);
                _host.MarkThreadRead(new ThreadKey(arrival.Account, arrival.ThreadId));
                break;
            case LoginCodeKind.Link link when link.Address.Scheme is "https" or "http":
                // Only web links: a sign-in link in a mail is untrusted text and never launches another kind of handler.
                _host.OpenUrl(link.Address);
                break;
            default:
                break;
        }
    }

    public void DismissHud() => _hud.Dismiss();

    /// <summary>The settings preview follows the controls live.</summary>
    public void PreviewHud() => _hud.Reposition(Settings.HudPosition, Settings.HudOffset, TimeSpan.FromSeconds(3));

    // Tray

    public IReadOnlyList<TrayEntry> BuildTrayMenu(DateTimeOffset now)
    {
        var accounts = _host.Accounts.Where(account => Focus.IsVisible(account.Id))
            .Select(account => new TrayAccountRow(account.Id, account.Name, account.Unread, _host.TintKeyOf(account.Id))).ToList();
        return TrayMenu.Build(TotalUnread, accounts, _recent.Current(now));
    }

    public void Perform(TrayEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        switch (entry)
        {
            case TrayAccountRow row:
                _host.SelectAccount(row.Account);
                _host.ShowMainWindow();
                break;
            case TrayCodeRow row:
                Activate(row.Arrival);
                break;
            case TrayCommandRow row:
                Perform(row.Action);
                break;
            default:
                break;
        }
    }

    public void Perform(TrayAction action)
    {
        switch (action)
        {
            case TrayAction.NewMessage:
                _host.Compose(new MailtoDraft());
                _host.ShowMainWindow();
                break;
            case TrayAction.CheckMail:
                _host.CheckMail();
                break;
            case TrayAction.OpenApp:
                _host.ShowMainWindow();
                break;
            case TrayAction.Settings:
                _host.ShowMainWindow();
                _host.OpenSettings();
                break;
            case TrayAction.Quit:
                _host.Quit();
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(action));
        }
    }

    // mailto

    /// <summary>
    /// A <c>mailto:</c> link: the composer opens filled in and the window comes forward. A link that arrives before the composer is
    /// ready (the app is still starting) waits for <see cref="ComposerReady"/>.
    /// </summary>
    public void OpenMailto(MailtoDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (!_composerReady)
        {
            _waiting.Add(draft);
            return;
        }

        _host.Compose(draft);
        _host.ShowMainWindow();
    }

    public void ComposerReady()
    {
        _composerReady = true;
        var waiting = _waiting.ToList();
        _waiting.Clear();
        foreach (var draft in waiting)
        {
            OpenMailto(draft);
        }
    }

    // Focus filter

    /// <summary>Shows only these accounts (null: all of them). Notifications follow it.</summary>
    public void ApplyFocus(IReadOnlySet<AccountId>? visible) => Focus = new FocusFilterState { VisibleAccounts = visible };

    public void Dispose()
    {
        _hud.Dispose();
        _clipboard.Dispose();
    }
}
