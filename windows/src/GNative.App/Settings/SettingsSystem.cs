using System.Diagnostics;
using System.Runtime.InteropServices;
using GNative.Desktop.Settings;
using Microsoft.Win32;

namespace GNative.App.Settings;

internal static partial class SettingsNative
{
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool MessageBeep(uint type);
}

/// <summary>The Windows side of Settings: who handles mailto:, the Settings app pages, the new-mail sound.</summary>
internal sealed class WindowsSystemSettings : ISystemSettings
{
    private const uint IconAsterisk = 0x40;

    public DefaultMailReader CurrentMailReader()
    {
        try
        {
            using var choice = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\Shell\Associations\UrlAssociations\mailto\UserChoice");
            if (choice?.GetValue("ProgId") is not string progId || progId.Length == 0)
            {
                return new DefaultMailReader("Not set", IsGNative: false);
            }

            using var key = Registry.ClassesRoot.OpenSubKey(progId);
            var name = key?.GetValue(null) as string;
            var isGNative = progId.Equals(GNative.Desktop.Shell.MailtoRegistration.ProgId, StringComparison.OrdinalIgnoreCase);
            return new DefaultMailReader(isGNative ? "Copera Mail" : (string.IsNullOrWhiteSpace(name) ? progId : name), isGNative);
        }
        catch (Exception exception) when (exception is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return new DefaultMailReader("Unknown", IsGNative: false);
        }
    }

    public void OpenDefaultApps() => Open("ms-settings:defaultapps");

    public void OpenNotificationSettings() => Open("ms-settings:notifications");

    public void PlayNewMailSound() => _ = SettingsNative.MessageBeep(IconAsterisk);

    private static void Open(string uri)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // The Settings app is missing or blocked by policy: there is nothing more to offer here.
        }
    }
}
