using System.Text.Json.Serialization;
using GNative.Core.Model;
using GNative.Core.Web;

namespace GNative.Core.Preferences;

// One record per Settings panel. Each panel is stored on its own (see PreferencesStorage), so a bad value in one never touches another.
// A panel saved by an older version lacks the newer keys: each falls back to its default (TolerantCoding), never dropping the panel.

/// <summary>General: the default reader, taskbar and tray, login codes and sound.</summary>
public sealed record GeneralPreferences
{
    /// <summary>The program that handles <c>mailto:</c>; null leaves the system as it is.</summary>
    public string? DefaultEmailReader { get; init; }

    public bool GroupIntoConversations { get; init; } = true;

    /// <summary>The unread count on the taskbar button (the Mac's Dock badge).</summary>
    public bool ShowDockBadge { get; init; } = true;

    /// <summary>The tray icon (the Mac's menu bar item).</summary>
    public bool ShowMenuBarItem { get; init; }

    public bool ShowUnreadCountInMenuBar { get; init; }

    /// <summary>How a sign-in code from a new message is shown (<see cref="LoginCodeDisplay.Hud"/> unless the user chose otherwise).</summary>
    public LoginCodeDisplay LoginCodeDisplay { get; init; } = LoginCodeDisplay.Hud;

    /// <summary>The on/off view of <see cref="LoginCodeDisplay"/>: off is "notification only".</summary>
    [JsonIgnore]
    public bool ShowLoginCodeHud
    {
        get => LoginCodeDisplay == LoginCodeDisplay.Hud;
        init => LoginCodeDisplay = value ? LoginCodeDisplay.Hud : LoginCodeDisplay.Notification;
    }

    public bool CopyLoginCodeAutomatically { get; init; }

    public ComposeFrom ComposeFrom { get; init; } = ComposeFrom.Automatic;

    /// <summary>The address used when <see cref="ComposeFrom"/> is <see cref="Preferences.ComposeFrom.Fixed"/>.</summary>
    public string? FixedComposeAddress { get; init; }

    public DeleteKeyAction DeleteKey { get; init; } = DeleteKeyAction.PromptForPreference;

    public bool PlaySoundEffects { get; init; } = true;

    public UpdateChannel SoftwareUpdates { get; init; } = UpdateChannel.Stable;

    /// <summary>"Hide taskbar icon": Copera Mail keeps running in the tray (the Mac's "Hide Dock icon").</summary>
    public bool HideDockIcon { get; init; }

    /// <summary>"Clear the clipboard 90 seconds after copying a code".</summary>
    public bool ClearClipboardAfterCode { get; init; }

    /// <summary>Where the code pop-up appears, and how far from the top or bottom edge of the screen.</summary>
    [JsonPropertyName("codeHUDPosition")]
    public CodeHUDPosition CodeHudPosition { get; init; } = CodeHUDPosition.BottomCenter;

    [JsonPropertyName("codeHUDOffset")]
    public double CodeHudOffset { get; init; } = CodeHUDPlacement.DefaultOffset;
}

public sealed record AppearancePreferences
{
    public AppTheme Theme { get; init; } = AppTheme.System;

    public TextSize TextSize { get; init; } = TextSize.Standard;

    public bool UseDarkBackgroundsForMessages { get; init; } = true;

    public ListDensity ListDensity { get; init; } = ListDensity.Standard;

    /// <summary>"Keep sidebar dark": the sidebar stays dark when the app is light.</summary>
    public bool KeepSidebarDark { get; init; }
}

public sealed record ListPreferences
{
    public SwipeKind LeftEdgeSwipe { get; init; } = SwipeKind.MarkUnread;

    public SwipeKind SecondaryLeftEdgeSwipe { get; init; } = SwipeKind.Star;

    public SwipeKind RightEdgeSwipe { get; init; } = SwipeKind.Archive;

    public SwipeKind SecondaryRightEdgeSwipe { get; init; } = SwipeKind.Trash;

    public NextSelection NextSelection { get; init; } = NextSelection.RowBelow;

    public bool ShowCountForStarred { get; init; } = true;

    public bool ShowCountForDrafts { get; init; } = true;

    public bool ShowUnreadCountForSpam { get; init; } = true;

    public bool ShowMoreSections { get; init; } = true;

    /// <summary>Lines of message preview in a row, 0 to 3.</summary>
    public int PreviewLines { get; init; } = 2;

    [JsonIgnore]
    public int ClampedPreviewLines => Math.Min(Math.Max(PreviewLines, 0), 3);

    public ValueList<FavoriteMailbox> Favorites { get; init; } = FavoriteMailbox.Factory;
}

public sealed record ReadingPreferences
{
    public ConversationOrder ConversationOrder { get; init; } = ConversationOrder.OldestFirst;

    public AttachmentOpener OpenAttachmentsIn { get; init; } = AttachmentOpener.InternalFolder;

    public bool PreventRemoteImages { get; init; }

    public bool PreventTracking { get; init; } = true;

    public MarkReadPolicy MarkRead { get; init; } = MarkReadPolicy.Immediately;

    /// <summary>Used when <see cref="MarkRead"/> is <see cref="MarkReadPolicy.AfterDelay"/>.</summary>
    public int MarkReadDelaySeconds { get; init; } = 3;

    /// <summary>"Show tracker count": how many trackers were blocked in a message.</summary>
    public bool ShowTrackerCount { get; init; } = true;

    /// <summary>"Show sender logos": a company's logo next to its mail (looked up on the sender's own domain).</summary>
    public bool ShowSenderLogos { get; init; } = true;

    /// <summary>"Message appearance in Dark Mode".</summary>
    public MessageDarkMode MessageDarkMode { get; init; } = MessageDarkMode.Automatic;
}

public sealed record WritingPreferences
{
    public UndoSendDelay UndoSend { get; init; } = UndoSendDelay.Seconds5;

    public SelectionQuoting SelectionQuoting { get; init; } = SelectionQuoting.AskMe;

    public ComposeFormat Format { get; init; } = ComposeFormat.RichText;

    public DefaultFont DefaultFont { get; init; } = DefaultFont.SansSerif;

    public bool ShowEntireAddress { get; init; }

    public bool InsertSignatureBeforeQuotedText { get; init; } = true;

    public ValueList<string> AddressSuggestionBlocklist { get; init; } = ValueList<string>.Empty;
}

/// <summary>Hours in minutes since midnight and weekdays 1 (Sunday) to 7, as the Mac's calendar numbers them.</summary>
public sealed record NotificationSchedule
{
    public bool Enabled { get; init; }

    public int StartMinute { get; init; } = 9 * 60;

    public int EndMinute { get; init; } = 18 * 60;

    public ValueList<int> Weekdays { get; init; } = [2, 3, 4, 5, 6];
}

public sealed record NotificationPreferences
{
    public bool Enabled { get; init; } = true;

    public BannerAction BannerAction { get; init; } = BannerAction.Archive;

    public NotificationSound Sound { get; init; } = NotificationSound.Standard;

    public NotificationSchedule Schedule { get; init; } = new();
}

public sealed record AIPreferences
{
    public bool Enabled { get; init; }

    public AIProvider Provider { get; init; } = AIProvider.Anthropic;

    /// <summary>Empty means the provider's default model.</summary>
    public string Model { get; init; } = string.Empty;

    public string WritingInstructions { get; init; } = string.Empty;

    /// <summary>The server of <see cref="AIProvider.OpenAICompatible"/> (Ollama, LM Studio...).</summary>
    [JsonPropertyName("compatibleBaseURL")]
    public string CompatibleBaseUrl { get; init; } = string.Empty;

    /// <summary>Codex only: Fast asks the CLI for its fast service tier (<c>service_tier="fast"</c>).</summary>
    public AISpeed Speed { get; init; } = AISpeed.Standard;

    /// <summary>Reasoning effort for the command-line agents; <see cref="AIEffortChoice.Default"/> leaves the CLI's own setting.</summary>
    public AIEffortChoice Effort { get; init; } = AIEffortChoice.Default;
}

public sealed record ShortcutPreferences
{
    public ShortcutSet Set { get; init; } = ShortcutSet.Gnative;
}

public sealed record AdvancedPreferences
{
    public bool VerboseLogging { get; init; }

    public bool ClientSideSnoozing { get; init; }

    public bool AdaptiveCacheManagement { get; init; } = true;

    /// <summary>"Download messages in the background": fetch the bodies of mail nobody opened yet, for offline reading and local search.</summary>
    public bool DownloadInBackground { get; init; } = true;
}

/// <summary>Every app-wide preference. One value per Settings panel.</summary>
public sealed record AppPreferences
{
    public GeneralPreferences General { get; init; } = new();

    public AppearancePreferences Appearance { get; init; } = new();

    public ListPreferences List { get; init; } = new();

    public ReadingPreferences Reading { get; init; } = new();

    public WritingPreferences Writing { get; init; } = new();

    public NotificationPreferences Notifications { get; init; } = new();

    public AIPreferences Ai { get; init; } = new();

    public ShortcutPreferences Shortcuts { get; init; } = new();

    public AdvancedPreferences Advanced { get; init; } = new();
}

/// <summary>Per account (the colour stays in the account colour store; it is not duplicated here).</summary>
public sealed record AccountPreferences
{
    /// <summary>The display name; null uses the name Google gave.</summary>
    public string? Description { get; init; }

    public NotifyScope Notify { get; init; } = NotifyScope.Inbox;

    public NotificationSound Sound { get; init; } = NotificationSound.Standard;

    /// <summary>Signature ids (they live in the store) for a new message and for a reply.</summary>
    [JsonPropertyName("newMessageSignatureID")]
    public string? NewMessageSignatureId { get; init; }

    [JsonPropertyName("replySignatureID")]
    public string? ReplySignatureId { get; init; }
}
