using GNative.Desktop.Shell;
using Microsoft.Win32;

namespace GNative.App.Shell;

/// <summary>
/// Writes the per-user registration that makes Copera Mail appear under Settings > Apps > Default apps > Email (the entries are in
/// <see cref="MailtoRegistration"/>). Windows protects the choice itself: only the user can make Copera Mail the default there.
/// </summary>
internal static class MailtoRegistrar
{
    public static void Register(string exePath)
    {
        foreach (var entry in MailtoRegistration.Entries(exePath))
        {
            using var key = Registry.CurrentUser.CreateSubKey(entry.KeyPath);
            key.SetValue(entry.Name ?? string.Empty, entry.Value, RegistryValueKind.String);
        }
    }

    public static bool IsRegistered(string exePath)
    {
        foreach (var entry in MailtoRegistration.Entries(exePath))
        {
            using var key = Registry.CurrentUser.OpenSubKey(entry.KeyPath);
            if (key?.GetValue(entry.Name ?? string.Empty) as string != entry.Value)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Removes the registration and nothing else (the uninstall hook calls this).</summary>
    public static void Unregister()
    {
        foreach (var path in MailtoRegistration.RemovableKeys)
        {
            Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
        }

        var value = MailtoRegistration.RegisteredApplicationValue;
        using var applications = Registry.CurrentUser.OpenSubKey(value.KeyPath, writable: true);
        applications?.DeleteValue(value.Name!, throwOnMissingValue: false);
    }
}
