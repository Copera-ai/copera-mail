using GNative.Core.Model;

namespace GNative.Core.Web;

/// <summary>
/// Settings › Reading &amp; Privacy › "Message appearance in Dark Mode". Automatic adapts mail to the dark theme; always light
/// uses a paper card. (Mirrors the Mac preference enum; the raw values are the same.)
/// </summary>
public enum MessageDarkMode
{
    Automatic,
    AlwaysLight,
}

/// <summary>
/// Colours and mode the message document is drawn with. Hex strings (<c>#RRGGBB</c>) so the web layer does not depend on the
/// design package; the app passes the design tokens.
/// </summary>
/// <param name="IsDark">The app theme is dark.</param>
/// <param name="TextHex">Text colour.</param>
/// <param name="SecondaryTextHex">Quote and secondary text colour.</param>
/// <param name="LinkHex">Link colour.</param>
/// <param name="RuleHex">Quote bar and rule colour.</param>
/// <param name="CodeBackgroundHex">Background of code.</param>
/// <param name="DarkMode">"Message appearance in Dark Mode": automatic picks the dark theme or a light "paper" card per message.</param>
/// <param name="BackgroundHex">The colour behind the message in the app (where the message sets no background); defaults per theme.</param>
/// <param name="FontSize">Body font size in CSS pixels.</param>
public sealed record MessageAppearance(
    bool IsDark,
    string TextHex,
    string SecondaryTextHex,
    string LinkHex,
    string RuleHex,
    string CodeBackgroundHex,
    MessageDarkMode DarkMode = MessageDarkMode.Automatic,
    string? BackgroundHex = null,
    int FontSize = 14);

/// <summary>What the document could not load, for the banner above the body.</summary>
public sealed record RemoteContentReport
{
    public RemoteContentReport()
    {
    }

    public RemoteContentReport(int remoteImageCount, IEnumerable<string> blockedTrackers)
    {
        ArgumentNullException.ThrowIfNull(blockedTrackers);
        RemoteImageCount = remoteImageCount;
        BlockedTrackers = blockedTrackers.ToValueList();
    }

    /// <summary>Remote images that "Load images" would show (trackers excluded).</summary>
    public int RemoteImageCount { get; init; }

    /// <summary>Hosts of the trackers that were blocked (known addresses and declared pixels), without repeats.</summary>
    public ValueList<string> BlockedTrackers { get; init; } = ValueList<string>.Empty;

    public bool HasBlockedImages => RemoteImageCount > 0;

    public bool IsEmpty => RemoteImageCount == 0 && BlockedTrackers.Count == 0;
}
