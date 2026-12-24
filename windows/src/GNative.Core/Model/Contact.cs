namespace GNative.Core.Model;

public enum ContactSource
{
    Contacts,
    OtherContacts,
    Directory,

    /// <summary>Only in suggestions: someone the user already wrote to.</summary>
    Sent,
}

internal static class ContactSourceWire
{
    public static string Wire(this ContactSource source) => source switch
    {
        ContactSource.OtherContacts => "other_contacts",
        ContactSource.Directory => "directory",
        ContactSource.Sent => "sent",
        _ => "contacts",
    };

    public static ContactSource Parse(string? text) => text switch
    {
        "other_contacts" => ContactSource.OtherContacts,
        "directory" => ContactSource.Directory,
        "sent" => ContactSource.Sent,
        _ => ContactSource.Contacts,
    };
}

/// <summary>A People API contact.</summary>
public sealed record Contact
{
    public Contact(
        string resourceName,
        ContactSource source = ContactSource.Contacts,
        string? displayName = null,
        string? givenName = null,
        string? familyName = null,
        string? photoUrl = null,
        ValueList<string>? emails = null)
    {
        ResourceName = resourceName;
        Source = source;
        DisplayName = displayName;
        GivenName = givenName;
        FamilyName = familyName;
        PhotoUrl = photoUrl;
        Emails = emails ?? ValueList<string>.Empty;
    }

    public string ResourceName { get; init; }

    public ContactSource Source { get; init; }

    public string? DisplayName { get; init; }

    public string? GivenName { get; init; }

    public string? FamilyName { get; init; }

    public string? PhotoUrl { get; init; }

    public ValueList<string> Emails { get; init; }
}

/// <summary>An autocomplete candidate; a higher <see cref="Score"/> is better.</summary>
public sealed record ContactSuggestion(string? Name, string Email, ContactSource Source, long Score);
