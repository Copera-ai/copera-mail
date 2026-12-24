using GNative.App.Theming;
using GNative.Core.Preferences;
using GNative.Desktop.Design;
using GNative.Desktop.Settings;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace GNative.App.Settings;

/// <summary>
/// The Settings window (Ctrl+comma): account bar, menu and panel, in its own window with the caption buttons over the top of the
/// account bar. Everything it edits goes straight to the stores, so there is no Save. Build it with a <see cref="SettingsModel"/>
/// and show it once per app: <see cref="Show"/> brings an open one forward.
/// </summary>
public sealed class SettingsWindow : Window
{
    private readonly SettingsModel _model;
    private readonly Action<AppTheme>? _themeChanged;
    private readonly SettingsRoot _content;
    private readonly Grid _frame = new();

    public SettingsWindow(SettingsModel model, Action<AppTheme>? themeChanged = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        _model = model;
        _themeChanged = themeChanged;
        Title = "Settings";
        var theme = SettingsTheme.ElementOf(model.Preferences.App.Appearance.Theme);
        _content = new SettingsRoot(model, () => Win32Interop.GetWindowFromWindowId(AppWindow.Id), OnThemePreferenceChanged, theme);
        _frame.Children.Add(_content.Root);
        _frame.RequestedTheme = theme;
        Content = _frame;
        ExtendsContentIntoTitleBar = true;
        SystemBackdrop = new MicaBackdrop();
        AppWindow.Resize(new SizeInt32(1040, 720));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = 940;
            presenter.PreferredMinimumHeight = 640;
        }

        _frame.ActualThemeChanged += (_, _) => ApplyCaptionColors();
        _frame.Loaded += (_, _) => ApplyCaptionColors();
    }

    /// <summary>Opens (or raises) the window; "Account Settings…" passes the scope first through <see cref="SettingsModel.Show"/>.</summary>
    public void Show()
    {
        Activate();
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } presenter)
        {
            presenter.Restore();
        }
    }

    private void OnThemePreferenceChanged()
    {
        var preference = _model.Preferences.App.Appearance.Theme;
        SettingsTheme.Apply(_frame, preference);
        _themeChanged?.Invoke(preference);
    }

    private void ApplyCaptionColors()
    {
        if (!AppWindowTitleBar.IsCustomizationSupported())
        {
            return;
        }

        var theme = _frame.ActualTheme;
        var bar = AppWindow.TitleBar;
        bar.ButtonBackgroundColor = Colors.Transparent;
        bar.ButtonInactiveBackgroundColor = Colors.Transparent;
        bar.ButtonForegroundColor = ThemeResources.Color(GnToken.Text, theme);
        bar.ButtonInactiveForegroundColor = ThemeResources.Color(GnToken.Text3, theme);
        bar.ButtonHoverBackgroundColor = ThemeResources.Color(GnToken.BgHover, theme);
        bar.ButtonHoverForegroundColor = ThemeResources.Color(GnToken.Text, theme);
        bar.ButtonPressedBackgroundColor = ThemeResources.Color(GnToken.Border, theme);
        bar.ButtonPressedForegroundColor = ThemeResources.Color(GnToken.Text, theme);
    }
}
