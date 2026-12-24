using GNative.App.Controls;
using GNative.Core.Mail;
using GNative.Desktop.Design;
using GNative.Desktop.Mail;
using GNative.Desktop.Settings;
using GNative.Desktop.ViewModels;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;

namespace GNative.App.Settings;

/// <summary>
/// The content of the Settings window: account bar (76), menu (212) and the panel. The account bar picks the scope; the menu lists
/// the app panels or the account's pages; the panel is built by its <see cref="PaneBase"/>.
/// </summary>
internal sealed class SettingsRoot : IPaneHost
{
    private const double MenuWidth = 212;
    private const double ContentMax = 760;

    private readonly SettingsModel _model;
    private readonly Func<nint> _window;
    private readonly Action _themeChanged;
    private readonly ThemeBinder _binder;
    private readonly Grid _root = new();
    private readonly StackPanel _rail = new() { Spacing = 6, Padding = new Thickness(0, 44, 0, 12) };
    private readonly StackPanel _menu = new() { Spacing = 2 };
    private readonly StackPanel _menuFooter = new() { Spacing = 6, Margin = new Thickness(14, 0, 14, 14) };
    private readonly Border _content = new();
    private readonly TextBlock _title = new() { FontSize = GnFont.Title + 6, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
    private TextBlock? _menuTitle;
    private TextBlock? _menuSubtitle;
    private PaneBase? _pane;
    private (bool Account, int Page) _built = (false, -1);
    private AccountId? _builtAccount;

    public SettingsRoot(SettingsModel model, Func<nint> window, Action themeChanged, ElementTheme initial)
    {
        _model = model;
        _window = window;
        _themeChanged = themeChanged;
        Theme = initial;
        _binder = new ThemeBinder(ThemeResources(initial));
        Build();
        _model.PropertyChanged += (_, args) => OnModelChanged(args.PropertyName);
        _model.Colors.Changed += (_, _) => RebuildRail();
        _root.ActualThemeChanged += (_, _) =>
        {
            Theme = _root.ActualTheme;
            _binder.Refresh(ThemeResources(_root.ActualTheme));
        };
    }

    public UIElement Root => _root;

    public XamlRoot? XamlRoot => _root.XamlRoot;

    public ElementTheme Theme { get; private set; }

    private static GnTheme ThemeResources(ElementTheme theme) => GNative.App.Theming.ThemeResources.ThemeOf(theme);

    public void ApplyTheme() => _themeChanged();

    public async Task<string?> PickProgramAsync(string title)
    {
        var picker = new Windows.Storage.Pickers.FileOpenPicker { SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.ComputerFolder };
        picker.FileTypeFilter.Add(".exe");
        picker.FileTypeFilter.Add(".cmd");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, _window());
        var file = await picker.PickSingleFileAsync();
        return file?.Path;
    }

    private void Build()
    {
        _binder.Bind(_ => _root.Background = _binder.Brush(GnToken.BgSurface));
        _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(GnSize.Rail) });
        _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(MenuWidth) });
        _root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var railBack = new Border { Background = _binder.Brush(GnToken.BgRail), Child = new ScrollViewer { Content = _rail, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden } };
        var menuBack = new Border { Background = _binder.Brush(GnToken.BgSide), BorderBrush = _binder.Brush(GnToken.Border), BorderThickness = new Thickness(1, 0, 1, 0), Child = BuildMenuColumn() };
        Grid.SetColumn(menuBack, 1);
        Grid.SetColumn(_content, 2);
        _root.Children.Add(railBack);
        _root.Children.Add(menuBack);
        _root.Children.Add(BuildContentColumn());
        RebuildRail();
        RebuildMenu();
        RebuildPane();
    }

    private Grid BuildMenuColumn()
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _menuTitle = new TextBlock { FontSize = GnFont.Title, FontWeight = FontWeights.SemiBold, Foreground = _binder.Brush(GnToken.Text), TextTrimming = TextTrimming.CharacterEllipsis };
        _menuSubtitle = new TextBlock { FontSize = GnFont.Hint, Foreground = _binder.Brush(GnToken.Text3), TextTrimming = TextTrimming.CharacterEllipsis };
        var head = new StackPanel { Margin = new Thickness(18, 44, 18, 12), Spacing = 2, Children = { _menuTitle, _menuSubtitle } };
        grid.Children.Add(head);
        var scroll = new ScrollViewer { Content = _menu, Padding = new Thickness(10, 0, 10, 0) };
        Grid.SetRow(scroll, 1);
        grid.Children.Add(scroll);
        Grid.SetRow(_menuFooter, 2);
        grid.Children.Add(_menuFooter);
        return grid;
    }

    private Grid BuildContentColumn()
    {
        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(80) });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(grid, 2);
        _title.Foreground = _binder.Brush(GnToken.Text);
        var search = new TextBox { PlaceholderText = "Search settings", Width = 220, VerticalAlignment = VerticalAlignment.Center, CornerRadius = new CornerRadius(GnRadius.Field), FontSize = GnFont.Control };
        foreach (var state in new[] { string.Empty, "PointerOver", "Focused" })
        {
            search.Resources["TextControlBackground" + state] = _binder.Brush(GnToken.BgInset);
        }

        search.Resources["TextControlForeground"] = _binder.Brush(GnToken.Text);
        search.Resources["TextControlForegroundFocused"] = _binder.Brush(GnToken.Text);
        search.Resources["TextControlForegroundPointerOver"] = _binder.Brush(GnToken.Text);
        search.Resources["TextControlPlaceholderForeground"] = _binder.Brush(GnToken.Text3);
        search.Resources["TextControlBorderBrush"] = _binder.Brush(GnToken.Border);
        AutomationProperties.SetName(search, "Search settings");
        search.TextChanged += (_, _) => _model.Search = search.Text;
        _model.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(SettingsModel.Search) && search.Text != _model.Search)
            {
                search.Text = _model.Search;
            }
        };
        var header = new Grid { Margin = new Thickness(32, 36, 32, 0) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(_title);
        Grid.SetColumn(search, 1);
        header.Children.Add(search);
        var scroll = new ScrollViewer { Content = _content, Padding = new Thickness(32, 8, 32, 32) };
        _content.MaxWidth = ContentMax;
        _content.HorizontalAlignment = HorizontalAlignment.Left;
        Grid.SetRow(scroll, 1);
        grid.Children.Add(header);
        grid.Children.Add(scroll);
        return grid;
    }

    private void OnModelChanged(string? name)
    {
        switch (name)
        {
            case nameof(SettingsModel.Scope):
                RebuildRail();
                RebuildMenu();
                RebuildPane();
                break;
            case nameof(SettingsModel.AppPane):
            case nameof(SettingsModel.AccountPage):
                RebuildMenu();
                RebuildPane();
                break;
            case nameof(SettingsModel.Search):
                RebuildMenu();
                break;
            default:
                break;
        }
    }

    private void RebuildRail()
    {
        _rail.Children.Clear();
        _rail.Children.Add(SpoolButton(new AccountSpoolControl
        {
            Kind = SpoolKind.All,
            TintKeys = [.. _model.Accounts.Select(account => TintKeys.For(_model.Tint(account.Id)))],
            IsActive = _model.Scope.IsAll,
        }, "All accounts", () => _model.Select(AccountScope.All)));
        foreach (var account in _model.Accounts)
        {
            var captured = account;
            _rail.Children.Add(SpoolButton(new AccountSpoolControl
            {
                Kind = SpoolKind.Account,
                Initial = account.Initial,
                TintKey = TintKeys.For(_model.Tint(account.Id)),
                IsActive = _model.Scope.Account == account.Id,
            }, account.Name, () => _model.Select(AccountScope.ForAccount(captured.Id))));
        }

        _rail.Children.Add(SpoolButton(new AccountSpoolControl { Kind = SpoolKind.Add }, "Add account", _model.OnAddAccount));
    }

    private static Button SpoolButton(AccountSpoolControl spool, string name, Action click)
    {
        var button = new Button { Content = spool, Padding = new Thickness(0), Style = (Style)Application.Current.Resources["GnPlainButtonStyle"], Width = GnSize.Rail, Height = GnSize.SpoolActiveRing + 6 };
        AutomationProperties.SetName(button, name);
        ToolTipService.SetToolTip(button, name);
        button.Click += (_, _) => click();
        return button;
    }

    private void RebuildMenu()
    {
        if (_menuTitle is not null && _menuSubtitle is not null)
        {
            _menuTitle.Text = _model.MenuTitle;
            _menuSubtitle.Text = _model.MenuSubtitle;
        }

        _title.Text = _model.ContentTitle;
        _menu.Children.Clear();
        if (_model.ShowsAccountPages)
        {
            foreach (var page in Enum.GetValues<AccountPage>())
            {
                var count = page == AccountPage.Filters ? _model.FilterCount(_model.Scope.Account!.Value) : null;
                _menu.Children.Add(MenuRow(page.Glyph(), page.Title(), _model.AccountPage == page, () => _model.AccountPage = page, count?.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            }
        }
        else
        {
            foreach (var pane in _model.VisiblePanes)
            {
                var captured = pane;
                _menu.Children.Add(MenuRow(pane.Glyph(), pane.Title(), _model.AppPane == pane, () => _model.AppPane = captured, null));
            }

            if (_model.VisiblePanes.Count == 0)
            {
                _menu.Children.Add(new TextBlock { Text = "No matching settings", FontSize = GnFont.Hint, Foreground = _binder.Brush(GnToken.Text3), Margin = new Thickness(10, 8, 10, 0) });
            }
        }

        _menuFooter.Children.Clear();
        if (_model.ShowsAccountPages)
        {
            var remove = new Button { Content = "Remove Account…", HorizontalAlignment = HorizontalAlignment.Stretch, Height = 30, CornerRadius = new CornerRadius(GnRadius.Control), BorderThickness = new Thickness(1) };
            remove.Resources["ButtonBackground"] = _binder.Brush(GnToken.BgRaised);
            remove.Resources["ButtonBackgroundPointerOver"] = _binder.Brush(GnToken.BgHover);
            remove.Resources["ButtonBorderBrush"] = _binder.Brush(GnToken.Border);
            remove.Resources["ButtonBorderBrushPointerOver"] = _binder.Brush(GnToken.Border);
            remove.Resources["ButtonForeground"] = _binder.Brush(GnToken.Danger);
            remove.Resources["ButtonForegroundPointerOver"] = _binder.Brush(GnToken.Danger);
            remove.Click += (_, _) => _ = RemoveAccountAsync();
            _menuFooter.Children.Add(remove);
        }

        _menuFooter.Children.Add(new TextBlock { Text = "gnative " + _model.Version, FontSize = GnFont.Hint, Foreground = _binder.Brush(GnToken.Text3) });
    }

    private Button MenuRow(string glyph, string title, bool selected, Action click, string? badge)
    {
        var grid = new Grid { ColumnSpacing = 10, Height = 34 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var token = selected ? GnToken.Text : GnToken.Text2;
        var icon = new FontIcon { Glyph = glyph, FontSize = 14, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), Foreground = _binder.Brush(token), VerticalAlignment = VerticalAlignment.Center };
        var label = new TextBlock { Text = title, FontSize = GnFont.Control, FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal, Foreground = _binder.Brush(token), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(label, 1);
        grid.Children.Add(icon);
        grid.Children.Add(label);
        if (badge is not null)
        {
            var count = new TextBlock { Text = badge, FontSize = GnFont.Counter + 1, Foreground = _binder.Brush(GnToken.Text3), VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(count, 2);
            grid.Children.Add(count);
        }

        var button = new Button
        {
            Content = new Border { Child = grid, Padding = new Thickness(10, 0, 10, 0), CornerRadius = new CornerRadius(GnRadius.Control), Background = selected ? _binder.Brush(GnToken.BgHover) : null },
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            Style = (Style)Application.Current.Resources["GnPlainButtonStyle"],
        };
        AutomationProperties.SetName(button, title);
        button.Click += (_, _) => click();
        return button;
    }

    private void RebuildPane()
    {
        var account = _model.SelectedAccount;
        var key = (account is not null, account is not null ? (int)_model.AccountPage : (int)_model.AppPane);
        if (key == _built && _builtAccount == account?.Id && _pane is not null)
        {
            return;
        }

        _built = key;
        _builtAccount = account?.Id;
        _pane?.Close();
        var context = new PaneContext(_model, _binder, this);
        _pane = account is { } selected
            ? (_model.AccountPage == AccountPage.Account ? new AccountPane(context, selected) : new FiltersPane(context, selected))
            : _model.AppPane switch
            {
                AppPane.General => new GeneralPane(context),
                AppPane.Appearance => new AppearancePane(context),
                AppPane.List => new ListPane(context),
                AppPane.Reading => new ReadingPane(context),
                AppPane.Writing => new WritingPane(context),
                AppPane.Notifications => new NotificationsPane(context),
                AppPane.Ai => new AiPane(context),
                AppPane.Shortcuts => new ShortcutsPane(context),
                _ => new AdvancedPane(context),
            };
        _content.Child = _pane.Build();
    }

    private async Task RemoveAccountAsync()
    {
        if (_model.SelectedAccount is not { } account)
        {
            return;
        }

        var revoke = new CheckBox { Content = "Also revoke gnative's access in my Google account", IsChecked = true, Foreground = _binder.Brush(GnToken.Text) };
        var body = new StackPanel { Spacing = 12 };
        body.Children.Add(new TextBlock { Text = $"{account.Email} is removed from this PC: its cached mail, drafts waiting to send and settings. Mail in Gmail is not touched, and other devices stay signed in.", TextWrapping = TextWrapping.Wrap, Foreground = _binder.Brush(GnToken.Text2) });
        body.Children.Add(revoke);
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = Theme,
            Title = $"Remove {account.Name}?",
            Content = body,
            PrimaryButtonText = "Remove Account",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            Background = _binder.Brush(GnToken.BgRaised),
            Foreground = _binder.Brush(GnToken.Text),
        };
        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            await _model.RemoveSelectedAccountAsync(revoke.IsChecked == true);
        }
    }
}
