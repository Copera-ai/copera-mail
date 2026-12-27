using GNative.App.Theming;
using GNative.Core.Mail;
using GNative.Desktop.Diagnostics;
using GNative.Desktop.Launch;
using GNative.Desktop.Mail;
using GNative.Desktop.Shell;
using GNative.Desktop.ViewModels;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.Graphics;
using WinRT.Interop;

namespace GNative.App.Shell;

/// <summary>
/// Everything that ties the app to Windows and is not a screen of its own (SystemIntegration.swift): the tray icon and its menu, the
/// code HUD, notifications, <c>mailto:</c>, the menus and their keys, Gmail's single keys, "Go to Folder", the taskbar button and badge,
/// and keeping the process alive in the tray when the window is closed. <see cref="MainWindow"/> creates one and gives it its window.
/// The other parts reach it through <see cref="Center"/> (register the commands of their screens), <see cref="Settings"/>,
/// <see cref="Integration"/> and the events below.
/// </summary>
internal sealed partial class ShellHost : IShellHost, IDisposable
{
    private readonly Window _window;
    private readonly FrameworkElement _root;
    private readonly MainWindowViewModel _model;
    private readonly LaunchOptions _options;
    private readonly DispatcherQueue _dispatcher;
    private readonly Action _showMainWindow;
    private readonly nint _hwnd;
    private readonly TrayIcon _tray;
    private readonly ToastNotifier _toasts = new();
    private readonly NotificationCoordinator _notifications;
    private readonly GoToFolderPanel _folders;
    private readonly List<KeyboardAccelerator> _accelerators = [];
    private TrayMenuWindow? _trayMenu;
    private IShortcutSource _shortcuts = DefaultShortcuts.Gnative();
    private SingleKeyRouter _keys;
    private bool _active;
    private bool _quitting;
    private bool _acceleratorsQueued;
    private Microsoft.Windows.AppLifecycle.AppInstance? _instance;

    public ShellHost(Window window, FrameworkElement root, GoToFolderPanel folders, MainWindowViewModel model, LaunchOptions options, Action showMainWindow)
    {
        _window = window;
        _root = root;
        _folders = folders;
        _model = model;
        _options = options;
        _showMainWindow = showMainWindow;
        _dispatcher = window.DispatcherQueue;
        _hwnd = WindowNative.GetWindowHandle(window);
        _tray = new TrayIcon(_hwnd);
        var time = new UiTimeProvider(_dispatcher);
        Settings = new DefaultShellSettings();
        Hud = new CodeHudWindow(_dispatcher, root.RequestedTheme, ScreenAnchor);
        Integration = new ShellIntegration(this, Settings, Hud, new ShellClipboard(_dispatcher), time);
        _keys = new SingleKeyRouter(() => _shortcuts, Center);
        _notifications = new NotificationCoordinator(new FixtureNotificationResponder(this), OpenIntentAsync);

        Center.Changed += (_, _) => QueueAccelerators();
        Settings.Changed += (_, _) => Apply();
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MainWindowViewModel.Accounts) or nameof(MainWindowViewModel.AllAccounts))
            {
                RefreshCounts();
            }
        };
        window.Activated += (_, args) => _active = args.WindowActivationState != WindowActivationState.Deactivated;
        window.AppWindow.Closing += OnClosing;
        _tray.Selected += (x, y) => _dispatcher.TryEnqueue(() => ToggleTrayMenu(x, y));
        _tray.ContextRequested += (x, y) => _dispatcher.TryEnqueue(() => ToggleTrayMenu(x, y));
        _toasts.Activated += arguments => _dispatcher.TryEnqueue(() => _ = _notifications.HandleAsync(arguments));
        folders.Chosen += choice => _model.GoToFolder(choice);
        root.KeyDown += OnKeyDown;
    }

    /// <summary>The commands every menu, key and tray row runs. Screens register theirs while they can do them.</summary>
    public MenuCommandCenter Center { get; } = new();

    /// <summary>The shell's preferences. The Preferences part feeds the stored values in with <see cref="DefaultShellSettings.Update"/>.</summary>
    public DefaultShellSettings Settings { get; }

    /// <summary>The code HUD, recent codes, tray menu model, <c>mailto:</c> queue and focus filter.</summary>
    public ShellIntegration Integration { get; }

    public CodeHudWindow Hud { get; }

    /// <summary>The notification centre the services post mail notifications through.</summary>
    public INotificationCenter Notifications => _toasts;

    /// <summary>The composer part subscribes: a <c>mailto:</c> link or "New Message" from the tray asks for a composer (empty draft: a plain new message).</summary>
    public event Action<MailtoDraft>? ComposeRequested;

    /// <summary>The sync part subscribes: a thread was read through a sign-in code (the HUD button, the tray row).</summary>
    public event Action<ThreadKey>? ThreadReadRequested;

    /// <summary>MainWindow subscribes: "New View…" opens the view editor.</summary>
    public event Action? NewViewRequested;

    // IShellHost

    public bool IsAppActive => _active;

    public IReadOnlyList<RailAccount> Accounts => _model.RailAccounts;

    public string TintKeyOf(AccountId account) => _model.TintKeyOf(account);

    public void ShowMainWindow() => _showMainWindow();

    public void OpenUrl(Uri address) => _ = Windows.System.Launcher.LaunchUriAsync(address);

    public void MarkThreadRead(ThreadKey key) => ThreadReadRequested?.Invoke(key);

    public void Compose(MailtoDraft draft)
    {
        if (ComposeRequested is { } handler)
        {
            handler(draft);
        }
        else
        {
            // The composer arrives with the writing phase; until then say so instead of dropping the link silently.
            Integration.ShowNotice(
                "New message",
                draft.To.Count == 0 && draft.Subject.Length == 0
                    ? "The composer arrives with the writing phase."
                    : "The composer arrives with the writing phase. The link was read: " + draft.To.Count + " recipient(s), subject " + (draft.Subject.Length == 0 ? "empty" : "set") + ".");
        }
    }

    /// <summary>The live app points this at the services' "synchronize everything"; without it a check only redraws.</summary>
    public Action? CheckMailHandler { get; set; }

    /// <summary>The live app sets the services as the responder of notification buttons (archive, trash, copy code).</summary>
    public INotificationResponder? Responder { get; set; }

    public void CheckMail()
    {
        if (CheckMailHandler is { } handler)
        {
            handler();
        }
        else
        {
            _model.Refresh();
        }
    }

    public void OpenSettings()
    {
        if (!Center.Perform(AppCommand.Settings))
        {
            Integration.ShowNotice("Settings", "Settings arrive with the preferences phase.");
        }
    }

    public void SelectAccount(AccountId account) => _model.SelectAccount(account);

    public void Quit() => QuitNow();

    // Start and stop

    /// <summary>Starts the shell once the window exists: the tray, the keys, the activations, the demo of the test runs.</summary>
    public void Start()
    {
        RegisterCommands();
        Apply();
        RebuildAccelerators();
        _ = _toasts.PrepareAsync();
        Integration.ComposerReady();
        HookActivation();
        if (MailtoParser.FromArguments(_options.Unrecognized) is { } draft)
        {
            Integration.OpenMailto(draft);
        }

        if (Environment.ProcessPath is { } exe && _options.Unrecognized.Contains("--register-mailto", StringComparer.Ordinal))
        {
            MailtoRegistrar.Register(exe);
        }
        else if (Environment.ProcessPath is { } installed && IsInstalledCopy(installed))
        {
            // The installed app keeps its registration in step with its own path (a dev build never writes the registry).
            if (!MailtoRegistrar.IsRegistered(installed))
            {
                MailtoRegistrar.Register(installed);
            }
        }

        RunDemoIfRequested();
    }

    /// <summary>"Quit Copera Mail", File > Exit and the updater's restart: really close, whatever the tray setting.</summary>
    public void QuitNow()
    {
        _quitting = true;
        _window.Close();
    }

    public void Dispose()
    {
        _tray.Dispose();
        _trayMenu?.Close();
        _toasts.Dispose();
        Integration.Dispose();
        if (_instance is not null)
        {
            _instance.Activated -= OnActivated;
        }

        try
        {
            Microsoft.Windows.BadgeNotifications.BadgeNotificationManager.Current.ClearBadge();
        }
        catch (Exception exception) when (exception is System.Runtime.InteropServices.COMException or InvalidOperationException or NotSupportedException)
        {
            // The badge is a courtesy.
        }
    }

    /// <summary>
    /// Alt+F4 and the close button hide the window while the tray icon is there: mail, push and notifications keep running.
    /// Without the tray icon the app ends with its window.
    /// </summary>
    private void OnClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_quitting || !_tray.IsVisible)
        {
            return;
        }

        args.Cancel = true;
        sender.Hide();
    }

    private bool IsInstalledCopy(string path) =>
        path.Contains(@"\current\", StringComparison.OrdinalIgnoreCase) && !_options.Unrecognized.Contains("--no-registration", StringComparer.Ordinal);

    /// <summary>Applies the preferences: the tray icon, the taskbar button, the badge, the tooltip.</summary>
    private void Apply()
    {
        var settings = Settings.Current;
        _window.AppWindow.IsShownInSwitchers = !settings.HideTaskbarButton;
        _tray.SetVisible(settings.TrayVisible);
        RefreshCounts();
    }

    private void RefreshCounts()
    {
        _tray.SetToolTip(Integration.TrayToolTip);
        try
        {
            var badge = Microsoft.Windows.BadgeNotifications.BadgeNotificationManager.Current;
            if (Integration.TaskbarBadge > 0)
            {
                badge.SetBadgeAsCount((uint)Integration.TaskbarBadge);
            }
            else
            {
                badge.ClearBadge();
            }
        }
        catch (Exception exception) when (exception is System.Runtime.InteropServices.COMException or InvalidOperationException or NotSupportedException)
        {
            // The badge is a courtesy: an unpackaged app on an old shell may not have one.
        }
    }

    private PointInt32 ScreenAnchor()
    {
        var bounds = _window.AppWindow;
        return new PointInt32(bounds.Position.X + (bounds.Size.Width / 2), bounds.Position.Y + (bounds.Size.Height / 2));
    }

    // Tray

    private void ToggleTrayMenu(int x, int y)
    {
        _trayMenu ??= new TrayMenuWindow(_root.RequestedTheme);
        if (_trayMenu.IsOpen)
        {
            _trayMenu.Hide();
            return;
        }

        _trayMenu.Show(Integration.BuildTrayMenu(DateTimeOffset.UtcNow), x, y, entry => _dispatcher.TryEnqueue(() => Integration.Perform(entry)));
    }

    // Notifications

    private Task OpenIntentAsync(NavigationIntent intent)
    {
        _dispatcher.TryEnqueue(() =>
        {
            _ = _model.Apply(intent);
            ShowMainWindow();
        });
        return Task.CompletedTask;
    }

    /// <summary>
    /// Forwards to <see cref="Responder"/> (the live services). Without one (fixtures) a click can only navigate; the buttons (archive,
    /// trash, copy code) need the store and do nothing.
    /// </summary>
    private sealed class FixtureNotificationResponder(ShellHost host) : INotificationResponder
    {
        public Task<NavigationIntent?> HandleAsync(string action, NotificationPayload payload)
        {
            if (host.Responder is { } live)
            {
                return live.HandleAsync(action, payload);
            }

            if (action != NotificationActions.Default)
            {
                return Task.FromResult<NavigationIntent?>(null);
            }

            var known = host._model.RailAccounts.Select(account => account.Id).ToHashSet();
            return Task.FromResult(NotificationRouter.Intent(payload, known));
        }
    }

    // mailto

    private void HookActivation()
    {
        try
        {
            _instance = Microsoft.Windows.AppLifecycle.AppInstance.GetCurrent();
            _instance.Activated += OnActivated;
        }
        catch (Exception exception) when (exception is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            _instance = null;
        }
    }

    /// <summary>A second launch (a mailto link clicked while Copera Mail runs) is redirected here by Program; the link is in its arguments.</summary>
    private void OnActivated(object? sender, Microsoft.Windows.AppLifecycle.AppActivationArguments args)
    {
        if (args.Kind != Microsoft.Windows.AppLifecycle.ExtendedActivationKind.Launch
            || args.Data is not Windows.ApplicationModel.Activation.ILaunchActivatedEventArgs launch)
        {
            return;
        }

        var draft = MailtoParser.FromCommandLine(launch.Arguments);
        _dispatcher.TryEnqueue(() =>
        {
            if (draft is not null)
            {
                Integration.OpenMailto(draft);
            }
        });
    }
}
