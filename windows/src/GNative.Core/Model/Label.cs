using GNative.Core.Mail;

namespace GNative.Core.Model;

public enum LabelKind
{
    System,
    User,
}

public enum LabelListVisibility
{
    Show,
    ShowIfUnread,
    Hide,
}

public enum MessageListVisibility
{
    Show,
    Hide,
}

public sealed record Label
{
    public Label(
        string id,
        AccountId accountId,
        string name,
        LabelKind kind = LabelKind.User,
        string? colorBackground = null,
        string? colorText = null,
        LabelListVisibility listVisibility = LabelListVisibility.Show,
        MessageListVisibility messageListVisibility = MessageListVisibility.Show)
    {
        Id = id;
        AccountId = accountId;
        Name = name;
        Kind = kind;
        ColorBackground = colorBackground;
        ColorText = colorText;
        ListVisibility = listVisibility;
        MessageListVisibility = messageListVisibility;
    }

    public string Id { get; init; }

    public AccountId AccountId { get; init; }

    public string Name { get; init; }

    public LabelKind Kind { get; init; }

    public string? ColorBackground { get; init; }

    public string? ColorText { get; init; }

    public LabelListVisibility ListVisibility { get; init; }

    public MessageListVisibility MessageListVisibility { get; init; }
}

/// <summary>The strings the SQL schema stores for the label enums (shared with the Mac app's database).</summary>
internal static class LabelWire
{
    public static string Wire(this LabelKind kind) => kind == LabelKind.System ? "system" : "user";

    public static LabelKind ParseKind(string? text) => text == "system" ? LabelKind.System : LabelKind.User;

    public static string Wire(this LabelListVisibility value) => value switch
    {
        LabelListVisibility.ShowIfUnread => "show_if_unread",
        LabelListVisibility.Hide => "hide",
        _ => "show",
    };

    public static LabelListVisibility ParseListVisibility(string? text) => text switch
    {
        "show_if_unread" => LabelListVisibility.ShowIfUnread,
        "hide" => LabelListVisibility.Hide,
        _ => LabelListVisibility.Show,
    };

    public static string Wire(this MessageListVisibility value) => value == MessageListVisibility.Hide ? "hide" : "show";

    public static MessageListVisibility ParseMessageListVisibility(string? text) =>
        text == "hide" ? MessageListVisibility.Hide : MessageListVisibility.Show;
}
