using GNative.App.Onboarding;
using GNative.App.Settings;
using GNative.App.Shell;
using GNative.App.Theming;
using GNative.Core.Accounts;
using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Core.Preferences;
using GNative.Desktop.Design;
using GNative.Desktop.Mail;
using GNative.Desktop.Onboarding;
using GNative.Desktop.Services;
using GNative.Desktop.Settings;
using GNative.Desktop.Shell;
using GNative.Desktop.ViewModels;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;

namespace GNative.App;

/// <summary>
/// The live half of the main window: real accounts, sign-in, search, actions with undo, the account menu, Settings and the first-run
/// window. The view model and the services hold the logic; this file wires them to the controls.
/// </summary>
public sealed partial class MainWindow
{
    private const int SearchDelayMilliseconds = 250;

    private readonly LiveApp? _live;
    private ShellPreferencesBridge? _bridge;
    private SettingsModel? _settingsModel;
    private SettingsWindow? _settingsWindow;
    private OnboardingWindow? _onboarding;
    private DispatcherQueueTimer? _toastTimer;
    private DispatcherQueueTimer? _searchTimer;
    private bool _settingSearchText;

    private void InitializeLive()
    {
        // The sample-data label belongs to --fixtures only.
        PreviewBorder.Visibility = _options.Fixtures ? Visibility.Visible : Visibility.Collapsed;
        AddAccountItem.IsEnabled = _live is not null;
        if (_live is not { } live)
        {
            return;
        }

        ViewModel.AttachServices(live.Services);
        ViewModel.AddAccountRequested += () => DispatcherQueue.TryEnqueue(() => ShowOnboarding(live, OnboardingMode.AddInbox));
        ViewModel.PropertyChanged += OnLiveViewModelChanged;
        ApplyThemePreference(live.Preferences.App.Appearance.Theme);
        live.Services.ActionFailed += (_, _, message) => DispatcherQueue.TryEnqueue(() => ViewModel.ShowToast(message));
        live.Preferences.Changed += change =>
        {
            if (change.Panel == PreferencePanel.Appearance)
            {
                DispatcherQueue.TryEnqueue(() => ApplyThemePreference(live.Preferences.App.Appearance.Theme));
            }
        };
        Root.KeyboardAccelerators.Add(Accelerator(VirtualKey.Z, VirtualKeyModifiers.Control, () => _ = ViewModel.UndoAsync()));
        Root.KeyboardAccelerators.Add(Accelerator(VirtualKey.K, VirtualKeyModifiers.Control, () => SearchBox.Focus(FocusState.Keyboard)));
        InitializeReader(live);
        RenderLive();
    }

    private static KeyboardAccelerator Accelerator(VirtualKey key, VirtualKeyModifiers modifiers, Action run)
    {
        var accelerator = new KeyboardAccelerator { Key = key, Modifiers = modifiers };
        accelerator.Invoked += (_, args) =>
        {
            run();
            args.Handled = true;
        };
        return accelerator;
    }

    /// <summary>The Appearance preference applies to the main window too; a forced <c>--theme</c> (screenshots) wins.</summary>
    private void ApplyThemePreference(AppTheme theme)
    {
        if (_options.Theme is not null)
        {
            return;
        }

        Root.RequestedTheme = SettingsTheme.ElementOf(theme);
    }

    private void DisposeLive()
    {
        _bridge?.Dispose();
        DisposeReader();
        _settingsWindow?.Close();
        _onboarding?.Close();
        if (_live is { } live)
        {
            _ = live.DisposeAsync().AsTask();
        }
    }

    // Shell wiring

    private void MountLiveShell(ShellHost shell)
    {
        if (_live is not { } live)
        {
            return;
        }

        live.Notifications.PointAt(shell.Notifications);
        shell.Responder = live.Services;
        shell.CheckMailHandler = ViewModel.CheckMail;
        live.Services.LoginCodeArrived += arrival => DispatcherQueue.TryEnqueue(() => shell.Integration.OnLoginCode(arrival));
        shell.ThreadReadRequested += key => _ = ViewModel.ActAsync(ThreadAction.MarkRead, [key]);
        _bridge = new ShellPreferencesBridge(live.Preferences, shell.Settings, shell.SetShortcuts);
        _bridge.Apply();
        var center = shell.Center;
        bool CanAct() => ViewModel.CanAct;
        center.Register(AppCommand.Archive, () => _ = ViewModel.ActAsync(ThreadAction.Archive), CanAct);
        center.Register(AppCommand.Trash, () => _ = ViewModel.ActAsync(ThreadAction.Trash), CanAct);
        center.Register(AppCommand.ReportSpam, () => _ = ViewModel.ActAsync(ThreadAction.ReportSpam), CanAct);
        center.Register(AppCommand.MarkUnread, () => _ = ViewModel.ActAsync(SelectedRow()?.IsUnread == true ? ThreadAction.MarkRead : ThreadAction.MarkUnread), CanAct);
        center.Register(AppCommand.Star, () => _ = ViewModel.ActAsync(SelectedRow()?.IsStarred == true ? ThreadAction.Unstar : ThreadAction.Star), CanAct);
        center.Register(AppCommand.MarkAllRead, ViewModel.MarkOpenMailboxRead);
        center.Register(AppCommand.MoveTo, () => ShowLabelPicker(move: true), CanAct);
        center.Register(AppCommand.EditLabels, () => ShowLabelPicker(move: false), CanAct);
        center.Register(AppCommand.AddAccount, ViewModel.RequestAddAccount);
        center.Register(AppCommand.Settings, () => OpenSettings(null));
        RegisterReaderCommands(center, shell);
    }

    private ThreadRow? SelectedRow() => ViewModel.SelectedThread?.Row;

    // View model to view

    private void OnLiveViewModelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainWindowViewModel.Toast):
                RenderToast();
                break;
            case nameof(MainWindowViewModel.Search):
                if (SearchBox.Text != ViewModel.Search)
                {
                    _settingSearchText = true;
                    SearchBox.Text = ViewModel.Search;
                    _settingSearchText = false;
                }

                break;
            case nameof(MainWindowViewModel.ListState):
            case nameof(MainWindowViewModel.NoAccounts):
            case nameof(MainWindowViewModel.FooterDotKind):
                RenderLive();
                break;
            default:
                break;
        }
    }

    private void RenderLive()
    {
        if (_live is null)
        {
            return;
        }

        var theme = Root.ActualTheme;
        SyncDot.Fill = ThemeResources.Brush(
            ViewModel.FooterDotKind switch
            {
                FooterDot.Ok => GnToken.Ok,
                FooterDot.Busy => GnToken.Text3,
                _ => GnToken.Danger,
            },
            theme);
        NoAccountsView.Visibility = ViewModel.NoAccounts ? Visibility.Visible : Visibility.Collapsed;
        if (ViewModel.ListStateAction is { } action)
        {
            ListActionButton.Content = action;
            ListActionButton.Visibility = Visibility.Visible;
        }
        else
        {
            ListActionButton.Visibility = Visibility.Collapsed;
        }
    }

    private void RenderToast()
    {
        _toastTimer?.Stop();
        if (ViewModel.Toast is not { } toast)
        {
            ToastHost.Visibility = Visibility.Collapsed;
            return;
        }

        ToastText.Text = toast.Text;
        ToastAction.Content = toast.ActionText;
        ToastAction.Visibility = toast.ActionText is null ? Visibility.Collapsed : Visibility.Visible;
        ToastHost.Visibility = Visibility.Visible;
        _toastTimer ??= DispatcherQueue.CreateTimer();
        _toastTimer.Interval = TimeSpan.FromSeconds(toast.Seconds);
        _toastTimer.IsRepeating = false;
        var shown = toast.Id;
        _toastTimer.Tick -= OnToastTick;
        _toastTimer.Tick += OnToastTick;
        _toastShown = shown;
        _toastTimer.Start();
    }

    private Guid _toastShown;

    private void OnToastTick(DispatcherQueueTimer sender, object args) => ViewModel.DismissToast(_toastShown);

    private async void ToastAction_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Toast is { Action: { } action } toast)
        {
            ViewModel.DismissToast(toast.Id);
            await action();
        }
    }

    // Controls

    private void AddAccount_Click(object sender, RoutedEventArgs e) => ViewModel.RequestAddAccount();

    private void ListAction_Click(object sender, RoutedEventArgs e) => ViewModel.RunListStateAction();

    private void Settings_Click(object sender, RoutedEventArgs e) => OpenSettings(null);

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_settingSearchText || _live is null)
        {
            return;
        }

        _searchTimer ??= DispatcherQueue.CreateTimer();
        _searchTimer.Interval = TimeSpan.FromMilliseconds(SearchDelayMilliseconds);
        _searchTimer.IsRepeating = false;
        _searchTimer.Tick -= OnSearchTick;
        _searchTimer.Tick += OnSearchTick;
        _searchTimer.Stop();
        _searchTimer.Start();
    }

    private void OnSearchTick(DispatcherQueueTimer sender, object args) => ViewModel.SetSearch(SearchBox.Text);

    private void SearchBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        switch (e.Key)
        {
            case VirtualKey.Enter:
                _searchTimer?.Stop();
                ViewModel.SetSearch(SearchBox.Text);
                e.Handled = true;
                break;
            case VirtualKey.Escape:
                SearchBox.Text = string.Empty;
                ViewModel.SetSearch(string.Empty);
                _ = ThreadList.Focus(FocusState.Programmatic);
                e.Handled = true;
                break;
            default:
                break;
        }
    }

    /// <summary>Scrolling near the end of the list asks for another page.</summary>
    private void NoteRealized(int index)
    {
        if (_live is null)
        {
            return;
        }

        ViewModel.NoteListActivity();
        if (index >= ViewModel.Entries.Count - 8)
        {
            ViewModel.LoadMore();
        }
    }

    // Context menus

    private void AppendLiveItems(MenuFlyout flyout)
    {
        if (_live is null || SelectedRow() is not { } row)
        {
            return;
        }

        var icons = new Microsoft.UI.Xaml.Media.FontFamily((string)Application.Current.Resources["GnIcons"]);
        flyout.Items.Add(new MenuFlyoutSeparator());
        var pin = new MenuFlyoutItem { Text = row.IsPinned ? "Unpin" : "Pin", Icon = new FontIcon { Glyph = "\uE718", FontFamily = icons } };
        pin.Click += (_, _) => _ = ViewModel.ActAsync(row.IsPinned ? ThreadAction.Unpin : ThreadAction.Pin);
        flyout.Items.Add(pin);
        var snooze = new MenuFlyoutSubItem { Text = "Snooze", Icon = new FontIcon { Glyph = "\uE823", FontFamily = icons } };
        var now = DateTimeOffset.Now;
        var tomorrow = new DateTimeOffset(now.Date.AddDays(1).AddHours(8), now.Offset);
        var daysToSaturday = ((int)DayOfWeek.Saturday - (int)now.DayOfWeek + 7) % 7;
        var weekend = new DateTimeOffset(now.Date.AddDays(daysToSaturday == 0 ? 7 : daysToSaturday).AddHours(9), now.Offset);
        var daysToMonday = ((int)DayOfWeek.Monday - (int)now.DayOfWeek + 7) % 7;
        var nextWeek = new DateTimeOffset(now.Date.AddDays(daysToMonday == 0 ? 7 : daysToMonday).AddHours(8), now.Offset);
        foreach (var (text, until) in new (string, DateTimeOffset)[] { ("Later today", now.AddHours(3)), ("Tomorrow", tomorrow), ("This weekend", weekend), ("Next week", nextWeek) })
        {
            var item = new MenuFlyoutItem { Text = text };
            var when = until;
            item.Click += (_, _) => _ = ViewModel.ActAsync(ThreadAction.Snooze(when));
            snooze.Items.Add(item);
        }

        flyout.Items.Add(snooze);
        if (row.SnoozedUntil is not null)
        {
            var wake = new MenuFlyoutItem { Text = "Unsnooze" };
            wake.Click += (_, _) => _ = ViewModel.ActAsync(ThreadAction.Unsnooze);
            flyout.Items.Add(wake);
        }
    }

    /// <summary>"Move to" and "Edit labels": the account's own labels, at the list.</summary>
    private void ShowLabelPicker(bool move)
    {
        if (SelectedRow() is not { } row)
        {
            return;
        }

        var labels = ViewModel.LabelsOf(row.Key.Account);
        var flyout = new MenuFlyout();
        if (labels.Count == 0)
        {
            flyout.Items.Add(new MenuFlyoutItem { Text = "No labels in this account", IsEnabled = false });
        }

        foreach (var label in labels)
        {
            var id = label.Id;
            var add = new MenuFlyoutItem { Text = move ? "Move to " + label.Name : "Add label " + label.Name };
            add.Click += (_, _) => _ = move ? ViewModel.MoveToAsync(id) : ViewModel.SetLabelAsync(id, applied: true);
            flyout.Items.Add(add);
        }

        if (!move && labels.Count > 0)
        {
            var remove = new MenuFlyoutSubItem { Text = "Remove label" };
            foreach (var label in labels)
            {
                var id = label.Id;
                var item = new MenuFlyoutItem { Text = label.Name };
                item.Click += (_, _) => _ = ViewModel.SetLabelAsync(id, applied: false);
                remove.Items.Add(item);
            }

            flyout.Items.Add(new MenuFlyoutSeparator());
            flyout.Items.Add(remove);
        }

        flyout.ShowAt(ThreadList);
    }

    /// <summary>Right-click on an account in the rail: Update app password (when the login expired), Account Settings, Remove account.</summary>
    private void Account_ContextRequested(UIElement sender, ContextRequestedEventArgs args)
    {
        if (_live is null || ((FrameworkElement)sender).DataContext is not AccountItemViewModel item)
        {
            return;
        }

        var account = item.Account;
        var flyout = new MenuFlyout();
        if (ViewModel.NeedsSignIn(account.Id))
        {
            var again = new MenuFlyoutItem { Text = "Update app password…" };
            again.Click += (_, _) => _ = UiTasks.RunAsync(() => ShowUpdatePasswordAsync(account));
            flyout.Items.Add(again);
        }

        var settings = new MenuFlyoutItem { Text = "Account Settings…" };
        settings.Click += (_, _) => OpenSettings(AccountScope.ForAccount(account.Id));
        flyout.Items.Add(settings);
        flyout.Items.Add(new MenuFlyoutSeparator());
        var remove = new MenuFlyoutItem { Text = "Remove account…" };
        remove.Click += (_, _) => _ = UiTasks.RunAsync(() => ConfirmRemoveAsync(account), _ => ViewModel.ShowToast("Couldn’t remove the account. Try again."));
        flyout.Items.Add(remove);
        if (args.TryGetPosition(sender, out var point))
        {
            flyout.ShowAt(sender, point);
        }
        else
        {
            flyout.ShowAt((FrameworkElement)sender);
        }

        args.Handled = true;
    }

    /// <summary>"Update app password…": asks for the new one, verifies it and restarts the account's sync (the view model shows the result).</summary>
    private async Task ShowUpdatePasswordAsync(RailAccount account)
    {
        if (Root.XamlRoot is null)
        {
            return;
        }

        var field = new PasswordBox { PlaceholderText = "App password" };
        AutomationProperties.SetName(field, "App password");
        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(new TextBlock
        {
            Text = $"Google stopped accepting the app password of {account.Email}. Paste a new one; spaces are fine. Mail stays here meanwhile.",
            TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(field);
        var help = new HyperlinkButton { Content = "Open App passwords", NavigateUri = LiveOnboardingEffects.AppPasswordsPage, Padding = new Thickness(0) };
        panel.Children.Add(help);
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = "Update app password",
            Content = panel,
            PrimaryButtonText = "Update",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Primary,
            RequestedTheme = Root.ActualTheme,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await ViewModel.UpdateAppPasswordAsync(account.Id, AppPasswordInput.Normalized(field.Password));
        }
    }

    private async Task ConfirmRemoveAsync(RailAccount account)
    {
        if (Root.XamlRoot is null)
        {
            return;
        }

        var panel = new StackPanel { Spacing = 12 };
        panel.Children.Add(new TextBlock
        {
            Text = $"{account.Email} and its mail are removed from this PC. Your mail at Google is not touched, and your other devices keep working.",
            TextWrapping = TextWrapping.Wrap,
        });
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = "Remove account?",
            Content = panel,
            PrimaryButtonText = "Remove",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            RequestedTheme = Root.ActualTheme,
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await ViewModel.RemoveAccountAsync(account.Id);
        }
    }

    // Settings

    /// <summary>Opens Settings (Ctrl+,); "Account Settings…" passes the account first.</summary>
    private void OpenSettings(AccountScope? scope, AppPane? pane = null)
    {
        if (_live is null && !_options.Fixtures)
        {
            _shell?.Integration.ShowNotice("Settings", "Settings need a signed-in app; start without --fixtures.");
            return;
        }

        _settingsModel ??= _live is { } live
            ? new SettingsModel(
                live.Preferences,
                live.Colors,
                live.Settings with { System = new WindowsSystemSettings(), Updates = _updates },
                () => ViewModel.RailAccounts)
            {
                Version = Version,
                OnAddAccount = ViewModel.RequestAddAccount,
            }
            : FixtureSettingsModel();
        if (scope is { } chosen)
        {
            _settingsModel.Show(chosen);
        }
        else if (pane is { } wanted)
        {
            _settingsModel.Select(AccountScope.All);
            _settingsModel.AppPane = wanted;
        }

        if (_settingsWindow is null)
        {
            _settingsWindow = new SettingsWindow(
                _settingsModel,
                ApplyThemePreference,
                _live?.Services,
                _options.Theme is { } forced ? (forced == GnTheme.Dark ? ElementTheme.Dark : ElementTheme.Light) : null);
            _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        }

        _settingsWindow.Show();
    }

    /// <summary>Settings over fictitious data, for the screenshots of <c>--fixtures</c>: nothing is read from or written to the real preferences.</summary>
    private SettingsModel FixtureSettingsModel()
    {
        var backend = new GNative.Core.Preferences.MemoryPreferencesBackend();
        return new SettingsModel(
            new GNative.Core.Preferences.PreferencesStore(backend),
            new AccountColorStore(backend, new Random(7)),
            new SettingsServices(new FixtureSettingsLibrary(true), new FixtureAccountAdmin(), new FixtureAiSettings(), new WindowsSystemSettings(), _updates),
            () => ViewModel.RailAccounts)
        {
            Version = Version,
        };
    }

    // First run

    private void OnLiveLoaded()
    {
        if (_options.ShowOriginal)
        {
            OpenFixtureOriginal();
        }

        if (_options.AccountSettings && ViewModel.RailAccounts is [{ } first, ..])
        {
            OpenSettings(AccountScope.ForAccount(first.Id));
        }

        if (_live is not { } live || _options.Fixtures)
        {
            return;
        }

        ViewModel.Refresh();
        if (OnboardingFlow.ShouldShow(live.Services.Preferences.OnboardingCompleted, ViewModel.RailAccounts.Count))
        {
            ShowOnboarding(live, OnboardingMode.FirstRun);
        }
    }

    private void ShowOnboarding(LiveApp live, OnboardingMode mode)
    {
        if (_onboarding is not null)
        {
            _onboarding.Activate();
            return;
        }

        var effects = new LiveOnboardingEffects(
            live.Services,
            address => _ = Launcher.LaunchUriAsync(address),
            () => Task.FromResult(true),
            () => _ = Launcher.LaunchUriAsync(new Uri("ms-settings:defaultapps")));
        var model = new OnboardingModel(effects, mode);
        var theme = Root.ActualTheme;
        _onboarding = new OnboardingWindow(model, theme);
        _onboarding.Closed += (_, _) =>
        {
            _onboarding = null;
            ViewModel.Refresh();
            if (model.Account is { } email
                && ViewModel.RailAccounts.FirstOrDefault(item => string.Equals(item.Email, email, StringComparison.OrdinalIgnoreCase)) is { } added)
            {
                ViewModel.AccountConnected(added.Id, email);
            }
        };
        _onboarding.Activate();
    }

    internal static void CopyToClipboard(string text)
    {
        var package = new DataPackage();
        package.SetText(text);
        Clipboard.SetContent(package);
    }
}
