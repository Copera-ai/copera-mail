namespace GNative.Desktop.Shell;

/// <summary>One registry value to write under <c>HKEY_CURRENT_USER</c> (a null name is the key's default value).</summary>
public sealed record RegistryEntry(string KeyPath, string? Name, string Value);

/// <summary>
/// What registering Copera Mail as a mail app takes (nothing is machine-wide: all under <c>HKCU</c>). Windows does not let an app make itself the
/// default: the registration makes Copera Mail appear in Settings > Apps > Default apps, and the user picks it there. The app writes these
/// entries; Setup and uninstall hooks write or remove them too. Pure, so the exact keys are tested.
/// </summary>
public static class MailtoRegistration
{
    public const string ProgId = "copera-mail.mailto";
    public const string AppKey = @"Software\Copera Mail";
    public const string CapabilitiesKey = @"Software\Copera Mail\Capabilities";
    public const string RegisteredApplicationsKey = @"Software\RegisteredApplications";
    public const string RegisteredName = "Copera Mail";
    public const string Description = "A native Gmail client.";

    /// <summary>The Settings page of the default mail app, with Copera Mail selected.</summary>
    public const string DefaultAppsUri = "ms-settings:defaultapps?registeredAppUser=Copera%20Mail";

    public static IReadOnlyList<RegistryEntry> Entries(string exePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(exePath);
        var classKey = @"Software\Classes\" + ProgId;
        return
        [
            new(classKey, null, "URL:MailTo"),
            new(classKey, "URL Protocol", string.Empty),
            new(classKey + @"\DefaultIcon", null, Quote(exePath) + ",0"),
            new(classKey + @"\shell\open\command", null, Quote(exePath) + " " + Quote("%1")),
            new(CapabilitiesKey, "ApplicationName", RegisteredName),
            new(CapabilitiesKey, "ApplicationDescription", Description),
            new(CapabilitiesKey + @"\URLAssociations", "mailto", ProgId),
            new(RegisteredApplicationsKey, RegisteredName, CapabilitiesKey),
        ];
    }

    /// <summary>The keys that hold all of the above (deleting these removes the registration, and nothing else).</summary>
    public static IReadOnlyList<string> RemovableKeys { get; } = [@"Software\Classes\" + ProgId, AppKey];

    /// <summary>The value to delete from <c>RegisteredApplications</c>.</summary>
    public static RegistryEntry RegisteredApplicationValue => new(RegisteredApplicationsKey, RegisteredName, CapabilitiesKey);

    private static string Quote(string text) => "\"" + text + "\"";
}
