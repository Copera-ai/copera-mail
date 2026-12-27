using GNative.Core.Preferences;
using GNative.Core.Web;

namespace GNative.Desktop.Settings;

/// <summary>The words Settings uses for each preference value (the labels of the app, in English; ported from SettingsTitles.swift).</summary>
public static class SettingsTitles
{
    /// <summary>The name a favorite shows in Settings: the system mailboxes by name, a label by its id (the part after the account).</summary>
    public static string Title(this FavoriteMailbox value)
    {
        if (value.Raw.StartsWith("label:", StringComparison.Ordinal))
        {
            var slash = value.Raw.IndexOf('/', StringComparison.Ordinal);
            return slash < 0 ? value.Raw[6..] : value.Raw[(slash + 1)..];
        }

        return value.Raw switch
        {
            "allMail" => "All Mail",
            { Length: > 0 } raw => char.ToUpperInvariant(raw[0]) + raw[1..],
            _ => string.Empty,
        };
    }

    public static string Title(this AppTheme value) => value switch
    {
        AppTheme.System => "System",
        AppTheme.Light => "Light",
        _ => "Dark",
    };

    public static string Title(this DeleteKeyAction value) => value switch
    {
        DeleteKeyAction.PromptForPreference => "Prompt for Preference",
        DeleteKeyAction.ArchiveRemovingCurrentLabel => "Archive (Remove Current Label)",
        DeleteKeyAction.ArchiveRemovingFromInbox => "Archive (Remove from Inbox)",
        _ => "Move to Trash",
    };

    public static string Title(this UpdateChannel value) => value == UpdateChannel.Stable ? "Stable" : "Latest";

    public static string Title(this ConversationOrder value) => value == ConversationOrder.OldestFirst ? "Oldest to Newest" : "Newest to Oldest";

    /// <summary>Windows has no "internal folder": the choice is the app's own attachments folder or Downloads.</summary>
    public static string Title(this AttachmentOpener value) =>
        value == AttachmentOpener.InternalFolder ? "Copera Mail's Attachments Folder" : "Downloads Folder";

    public static string Title(this MessageDarkMode value) => value == MessageDarkMode.Automatic ? "Automatic" : "Always light";

    public static string Title(this MarkReadPolicy value) => value switch
    {
        MarkReadPolicy.Immediately => "Immediately",
        MarkReadPolicy.AfterDelay => "After a Delay",
        MarkReadPolicy.Manually => "Manually",
        _ => "Only in the Message Window",
    };

    public static string Title(this NextSelection value) => value switch
    {
        NextSelection.RowBelow => "Row Below",
        NextSelection.RowAbove => "Row Above",
        _ => "None",
    };

    public static string Title(this ListDensity value) => value switch
    {
        ListDensity.Dense => "Dense",
        ListDensity.Compact => "Compact",
        ListDensity.Standard => "Default",
        _ => "Expanded",
    };

    public static string Title(this SwipeKind value) => value switch
    {
        SwipeKind.MarkUnread => "Unread",
        SwipeKind.Star => "Star",
        SwipeKind.Archive => "Archive",
        _ => "Trash",
    };

    /// <summary>Segoe Fluent Icons code point.</summary>
    public static string Glyph(this SwipeKind value) => value switch
    {
        SwipeKind.MarkUnread => "\uE715",
        SwipeKind.Star => "\uE734",
        SwipeKind.Archive => "\uE7B8",
        _ => "\uE74D",
    };

    public static string Title(this ComposeFrom value) => value switch
    {
        ComposeFrom.Automatic => "Automatically select best account",
        ComposeFrom.SelectedAccount => "Selected account",
        _ => "Always the same address",
    };

    public static string Title(this UndoSendDelay value) => value == UndoSendDelay.Disabled ? "Off" : $"{(int)value} seconds";

    public static string Title(this ComposeFormat value) => value == ComposeFormat.RichText ? "Rich Text" : "Plain Text";

    public static string Title(this DefaultFont value) => value switch
    {
        DefaultFont.SansSerif => "Sans Serif",
        DefaultFont.Serif => "Serif",
        DefaultFont.Monospace => "Monospace",
        DefaultFont.Wide => "Wide",
        _ => "Narrow",
    };

    public static string Title(this SelectionQuoting value) => value switch
    {
        SelectionQuoting.AskMe => "Ask me",
        SelectionQuoting.EntireMessage => "Quote the entire message",
        _ => "Quote the selected text",
    };

    public static string Title(this BannerAction value) => value switch
    {
        BannerAction.Archive => "Archive",
        BannerAction.MarkRead => "Mark as Read",
        _ => "Move to Trash",
    };

    /// <summary>The toast button and the banner preview.</summary>
    public static string ButtonTitle(this BannerAction value) => value switch
    {
        BannerAction.Archive => "Archive",
        BannerAction.MarkRead => "Mark as Read",
        _ => "Trash",
    };

    public static string Glyph(this BannerAction value) => value switch
    {
        BannerAction.Archive => "\uE7B8",
        BannerAction.MarkRead => "\uE8C3",
        _ => "\uE74D",
    };

    public static string Title(this NotificationSound value) => value == NotificationSound.Standard ? "Default" : "None";

    public static string Title(this NotifyScope value) => value switch
    {
        NotifyScope.All => "All new mail",
        NotifyScope.Inbox => "Inbox only",
        NotifyScope.Important => "Important only",
        _ => "Off",
    };

    public static string Title(this AISpeed value) => value == AISpeed.Standard ? "Standard" : "Fast";

    public static string Title(this AIEffortChoice value) => value switch
    {
        AIEffortChoice.Default => "Default",
        AIEffortChoice.Low => "Low",
        AIEffortChoice.Medium => "Medium",
        AIEffortChoice.High => "High",
        AIEffortChoice.Xhigh => "Extra high",
        _ => "Max",
    };
}
