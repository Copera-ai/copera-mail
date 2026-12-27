namespace GNative.Desktop.Settings;

/// <summary>The panels of "All accounts" (HANDOFF section 6), in menu order.</summary>
public enum AppPane
{
    General,
    Appearance,
    List,
    Reading,
    Writing,
    Notifications,
    Ai,
    Shortcuts,
    Advanced,
}

/// <summary>The pages of one account.</summary>
public enum AccountPage
{
    Account,
}

public static class SettingsPanes
{
    public static string Title(this AppPane pane) => pane switch
    {
        AppPane.General => "General",
        AppPane.Appearance => "Appearance",
        AppPane.List => "List & Swipes",
        AppPane.Reading => "Reading & Privacy",
        AppPane.Writing => "Writing",
        AppPane.Notifications => "Notifications",
        AppPane.Ai => "AI",
        AppPane.Shortcuts => "Shortcuts",
        _ => "Advanced",
    };

    /// <summary>Segoe Fluent Icons code point of the menu row.</summary>
    public static string Glyph(this AppPane pane) => pane switch
    {
        AppPane.General => "\uE713",
        AppPane.Appearance => "\uE790",
        AppPane.List => "\uE8A1",
        AppPane.Reading => "\uE736",
        AppPane.Writing => "\uE70F",
        AppPane.Notifications => "\uEA8F",
        AppPane.Ai => "\uE945",
        AppPane.Shortcuts => "\uE765",
        _ => "\uE90F",
    };

    /// <summary>Words the "Search settings" field matches, besides the title.</summary>
    public static IReadOnlyList<string> Keywords(this AppPane pane) => pane switch
    {
        AppPane.General =>
            ["delete key", "sound", "taskbar", "tray", "default email reader", "sign-in code", "clipboard", "updates", "signatures", "templates"],
        AppPane.Appearance => ["theme", "dark", "light", "text size", "sidebar", "message background"],
        AppPane.List => ["swipe", "next selection", "list style", "density", "badge", "more sections", "favorites"],
        AppPane.Reading => ["mark read", "conversation", "order", "attachments", "remote images", "tracking", "trackers", "sender logos"],
        AppPane.Writing => ["compose from", "undo send", "templates", "signatures", "address suggestions", "format", "font"],
        AppPane.Notifications => ["banner", "sound", "alerts", "tray", "unread count", "taskbar badge"],
        AppPane.Ai => ["provider", "claude", "codex", "openai", "anthropic", "key", "model", "writing instructions", "privacy"],
        AppPane.Shortcuts => ["keys", "gmail", "apple mail", "keyboard", "ctrl"],
        _ => ["cache", "snoozing", "labs", "push", "reset", "favorites", "failed actions", "storage", "updates"],
    };

    public static bool Matches(this AppPane pane, string query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var needle = query.Trim().ToLowerInvariant();
        return needle.Length == 0
            || pane.Title().Contains(needle, StringComparison.OrdinalIgnoreCase)
            || pane.Keywords().Any(word => word.Contains(needle, StringComparison.Ordinal));
    }

    public static string Title(this AccountPage page) => page == AccountPage.Account ? "Account" : throw new ArgumentOutOfRangeException(nameof(page));

    public static string Glyph(this AccountPage page) => page == AccountPage.Account ? "\uE715" : throw new ArgumentOutOfRangeException(nameof(page));
}
