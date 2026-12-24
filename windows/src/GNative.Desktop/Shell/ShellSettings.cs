using GNative.Core.Preferences;
namespace GNative.Desktop.Shell;

/// <summary>
/// The preferences the shell reads (Settings > General). Names follow the Mac's: the Dock icon is the taskbar button, the menu bar item is
/// the tray icon. The Preferences part supplies the real values by implementing <see cref="IShellSettingsSource"/>.
/// </summary>
public sealed record ShellSettings
{
    /// <summary>"Hide Dock icon": no taskbar button, the tray icon is the way back in.</summary>
    public bool HideTaskbarButton { get; init; }

    /// <summary>
    /// "Show menu bar item". The Mac default is off; here it is on, because closing the window of a mail client must not end the
    /// process on Windows (the tray icon is what keeps mail, push and notifications running).
    /// </summary>
    public bool ShowTrayIcon { get; init; } = true;

    /// <summary>"Show unread count in menu bar": the count in the tray icon's tooltip.</summary>
    public bool ShowUnreadInTray { get; init; }

    /// <summary>"Show Dock badge": the unread count on the taskbar button.</summary>
    public bool ShowTaskbarBadge { get; init; } = true;

    public bool ShowLoginCodeHud { get; init; } = true;

    public bool CopyLoginCodeAutomatically { get; init; }

    public bool ClearClipboardAfterCode { get; init; }

    public CodeHUDPosition HudPosition { get; init; } = CodeHUDPosition.BottomCenter;

    public double HudOffset { get; init; } = HudPlacement.DefaultOffset;

    /// <summary>The tray icon shows with "Hide taskbar button" (it is the way back in), "Show tray icon" or "Show unread count".</summary>
    public bool TrayVisible => HideTaskbarButton || ShowTrayIcon || ShowUnreadInTray;
}

public interface IShellSettingsSource
{
    ShellSettings Current { get; }

    event EventHandler? Changed;
}

/// <summary>The defaults, until the Preferences part provides the stored values.</summary>
public sealed class DefaultShellSettings : IShellSettingsSource
{
    public ShellSettings Current { get; private set; } = new();

    public event EventHandler? Changed;

    public void Update(ShellSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Current = settings;
        Changed?.Invoke(this, EventArgs.Empty);
    }
}
