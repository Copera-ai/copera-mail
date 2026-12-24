using GNative.Core.Preferences;
using GNative.Desktop.Design;
using Microsoft.UI.Xaml;

namespace GNative.App.Settings;

/// <summary>Maps the Appearance preference to the theme a window root is shown in.</summary>
internal static class SettingsTheme
{
    public static ElementTheme ElementOf(AppTheme theme) => theme switch
    {
        AppTheme.Light => ElementTheme.Light,
        AppTheme.Dark => ElementTheme.Dark,
        _ => ElementTheme.Default,
    };

    public static void Apply(FrameworkElement root, AppTheme theme)
    {
        ArgumentNullException.ThrowIfNull(root);
        root.RequestedTheme = ElementOf(theme);
    }

    public static GnTheme Of(FrameworkElement root) => GNative.App.Theming.ThemeResources.ThemeOf(root.ActualTheme);
}
