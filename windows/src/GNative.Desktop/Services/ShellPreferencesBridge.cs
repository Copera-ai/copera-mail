using GNative.Core.Preferences;
using GNative.Desktop.Shell;

namespace GNative.Desktop.Services;

/// <summary>
/// Feeds the stored preferences to the shell (taskbar badge, tray, code pop-up, clipboard, shortcut set) and keeps it in step
/// when Settings changes them. Everything the shell reads about the user's choices comes through here.
/// </summary>
public sealed class ShellPreferencesBridge : IDisposable
{
    private readonly PreferencesStore _store;
    private readonly DefaultShellSettings _target;
    private readonly Action<IShortcutSource> _setShortcuts;
    private ShortcutSet? _appliedSet;

    public ShellPreferencesBridge(PreferencesStore store, DefaultShellSettings target, Action<IShortcutSource> setShortcuts)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(setShortcuts);
        _store = store;
        _target = target;
        _setShortcuts = setShortcuts;
        _store.Changed += OnChanged;
    }

    /// <summary>The shell settings the preferences describe.</summary>
    public static ShellSettings Map(AppPreferences app)
    {
        ArgumentNullException.ThrowIfNull(app);
        var general = app.General;
        return new ShellSettings
        {
            HideTaskbarButton = general.HideDockIcon,
            ShowTrayIcon = general.ShowMenuBarItem,
            ShowUnreadInTray = general.ShowUnreadCountInMenuBar,
            ShowTaskbarBadge = general.ShowDockBadge,
            ShowLoginCodeHud = general.ShowLoginCodeHud,
            CopyLoginCodeAutomatically = general.CopyLoginCodeAutomatically,
            ClearClipboardAfterCode = general.ClearClipboardAfterCode,
            HudPosition = general.CodeHudPosition,
            HudOffset = general.CodeHudOffset,
        };
    }

    /// <summary>Applies the current values now (the shell calls it once it can take them).</summary>
    public void Apply()
    {
        var app = _store.App;
        _target.Update(Map(app));
        if (_appliedSet != app.Shortcuts.Set)
        {
            _appliedSet = app.Shortcuts.Set;
            _setShortcuts(DefaultShortcuts.For(app.Shortcuts.Set switch
            {
                ShortcutSet.AppleMail => ShortcutSetKind.AppleMail,
                ShortcutSet.Gmail => ShortcutSetKind.Gmail,
                _ => ShortcutSetKind.Gnative,
            }));
        }
    }

    private void OnChanged(PreferenceChange change)
    {
        if (change.Panel is PreferencePanel.General or PreferencePanel.Shortcuts)
        {
            Apply();
        }
    }

    public void Dispose() => _store.Changed -= OnChanged;
}
