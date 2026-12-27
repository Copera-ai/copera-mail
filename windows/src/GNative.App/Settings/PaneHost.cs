using GNative.Desktop.Services;
using GNative.Desktop.Settings;
using Microsoft.UI.Xaml;

namespace GNative.App.Settings;

/// <summary>What a pane needs from the window it sits in.</summary>
internal interface IPaneHost
{
    XamlRoot? XamlRoot { get; }

    ElementTheme Theme { get; }

    /// <summary>The system file picker (Locate…); null when the user cancels.</summary>
    Task<string?> PickProgramAsync(string title);

    /// <summary>Shows the preferred theme on every window of the app.</summary>
    void ApplyTheme();
}

/// <summary>Everything a pane is built from.</summary>
internal sealed record PaneContext(SettingsModel Model, ThemeBinder Binder, IPaneHost Host, AppServices? Services = null);
