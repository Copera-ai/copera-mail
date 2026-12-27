using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GNative.Core.Preferences;

// Every enum is stored by name (camelCase) or, for UndoSendDelay, by number, so the stored JSON stays readable and a value a newer
// build wrote that this build does not know is dropped by the tolerant decoder (the field falls back to its default) instead of
// failing the whole panel. The names match the Mac app's raw values.

public enum AppTheme
{
    System,
    Light,
    Dark,
}

/// <summary>The row height of the message list.</summary>
public enum ListDensity
{
    Dense,
    Compact,
    Standard,
    Expanded,
}

public enum SwipeKind
{
    MarkUnread,
    Star,
    Archive,
    Trash,
}

public enum NextSelection
{
    RowBelow,
    RowAbove,
    None,
}

public enum ConversationOrder
{
    OldestFirst,
    NewestFirst,
}

public enum AttachmentOpener
{
    InternalFolder,
    DownloadsFolder,
}

public enum MarkReadPolicy
{
    Immediately,
    AfterDelay,
    Manually,
    OnlyInWindow,
}

public enum DeleteKeyAction
{
    PromptForPreference,
    ArchiveRemovingCurrentLabel,
    ArchiveRemovingFromInbox,
    Trash,
}

public enum UpdateChannel
{
    Stable,
    Latest,
}

public enum ComposeFrom
{
    Automatic,
    SelectedAccount,
    Fixed,
}

public enum ComposeFormat
{
    RichText,
    PlainText,
}

public enum DefaultFont
{
    SansSerif,
    Serif,
    Monospace,
    Wide,
    Narrow,
}

/// <summary>Seconds a sent message waits before it leaves. <see cref="Disabled"/> sends at once. Stored as the number of seconds.</summary>
[JsonConverter(typeof(NumericEnumConverter<UndoSendDelay>))]
public enum UndoSendDelay
{
    Disabled = 0,
    Seconds5 = 5,
    Seconds10 = 10,
    Seconds20 = 20,
    Seconds30 = 30,
}

public enum SelectionQuoting
{
    AskMe,
    EntireMessage,
    SelectedText,
}

public enum BannerAction
{
    Archive,
    Trash,
    MarkRead,
}

public enum NotificationSound
{
    Standard,
    None,
}

/// <summary>"Notify me about" of one account.</summary>
public enum NotifyScope
{
    All,
    Inbox,
    Important,
    None,
}

public enum ShortcutSet
{
    Gnative,
    AppleMail,
    Gmail,
}

/// <summary>Codex's service tier: Fast is quicker (and uses the plan faster), Standard is the CLI default.</summary>
public enum AISpeed
{
    Standard,
    Fast,
}

/// <summary>Reasoning effort for Codex and the Claude CLI. <see cref="Default"/> passes nothing. The lower-case names are what both CLIs take.</summary>
public enum AIEffortChoice
{
    Default,
    Low,
    Medium,
    High,
    Xhigh,
    Max,
}

/// <summary>Which AI the user chose. <c>ClaudeCode</c> and <c>Codex</c> run the user's own CLI; the others take a key kept encrypted.</summary>
public enum AIProvider
{
    Anthropic,
    Openai,
    Google,
    LocalAgent,
    ClaudeCode,
    Codex,
    OpenAICompatible,
}

/// <summary>How a login code that arrives in the background is shown (Settings, General, Sign-in Codes).</summary>
public enum LoginCodeDisplay
{
    /// <summary>The card at the configured screen position.</summary>
    Hud,

    /// <summary>Only the system notification of the message.</summary>
    Notification,
}

/// <summary>Where the sign-in code pop-up sits on the screen (Settings, General, Sign-in Codes).</summary>
public enum CodeHUDPosition
{
    BottomCenter,
    TopCenter,
    TopRight,
    BottomRight,
}

/// <summary>Reads and writes an enum as its number and refuses a number that is not one of its members.</summary>
public sealed class NumericEnumConverter<T> : JsonConverter<T>
    where T : struct, Enum
{
    public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.Number || !reader.TryGetInt32(out var number))
        {
            throw new JsonException("Expected a whole number.");
        }

        var value = (T)Enum.ToObject(typeof(T), number);
        return Enum.IsDefined(value) ? value : throw new JsonException("Not a known value.");
    }

    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteNumberValue(Convert.ToInt32(value, CultureInfo.InvariantCulture));
    }
}
