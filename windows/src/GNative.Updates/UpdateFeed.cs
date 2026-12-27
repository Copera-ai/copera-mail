namespace GNative.Updates;

/// <summary>Where updates come from (windows/RELEASING.md).</summary>
public static class UpdateFeed
{
    /// <summary>
    /// The fixed <c>windows-feed</c> release. Never <c>releases/latest</c>: that one belongs to the macOS app's Sparkle feed.
    /// </summary>
    public const string DefaultUrl = "https://github.com/Copera-ai/copera-mail/releases/download/windows-feed";
}
