namespace GNative.Core.Avatar;

/// <summary>Module marker for the avatar engine (the Swift <c>GNAvatarModule</c>).</summary>
public static class AvatarModule
{
    public const string Name = "GNAvatar";
}

/// <summary>Where the image came from.</summary>
public enum AvatarKind
{
    /// <summary>A contact photo (or the user's own profile photo).</summary>
    Contact,

    /// <summary>A BIMI logo (validated SVG).</summary>
    Bimi,

    /// <summary>The organizational domain's icon (PNG, ICO, JPEG, GIF or WebP).</summary>
    Favicon,
}

/// <summary>An image ready on disk.</summary>
public sealed record AvatarImage(string FilePath, AvatarKind Kind);

/// <summary>Addresses whose image changed: the sync forwards them so the UI redraws.</summary>
public sealed record AvatarsUpdated(IReadOnlyList<string> Addresses)
{
    /// <summary>Nothing changed.</summary>
    public static AvatarsUpdated None { get; } = new([]);

    public bool IsEmpty => Addresses.Count == 0;
}

/// <summary>A contact with a photo, as the sync already stores it (the People API photo URL).</summary>
/// <param name="Address">The contact's email address.</param>
/// <param name="Url">The photo URL as the People API delivered it. Kept as text: a malformed one is a cached miss, not an error.</param>
public sealed record ContactPhoto(string Address, [property: System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Design", "CA1056:URI-like properties should not be strings", Justification = "Untrusted text from the People API; parsed and validated at use.")] string Url);
