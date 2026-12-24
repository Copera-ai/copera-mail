using System.Text.Json;
using GNative.Core.Web;

namespace GNative.Desktop.Reader;

/// <summary>A key the page could not use itself and forwards to the app (Ctrl+F, zoom, shortcuts of the main window).</summary>
public sealed record ForwardedKey(string Key, bool Ctrl, bool Shift, bool Alt);

/// <summary>
/// A message from the conversation page. The page can ask for the typed things below and nothing else: anything unknown or
/// malformed parses to null (a message frame cannot post at all, only our own page can).
/// </summary>
public abstract record PageEvent
{
    /// <summary>Longest text a page message may carry (the reply box), so a runaway page cannot flood the app.</summary>
    public const int MaxTextLength = 200_000;

    private PageEvent()
    {
    }

    public sealed record Ready : PageEvent;

    public sealed record ToggleOpen(string Id) : PageEvent;

    public sealed record ToggleDetails(string Id) : PageEvent;

    public sealed record ToggleQuote(string Id) : PageEvent;

    public sealed record ExpandEarlier : PageEvent;

    public sealed record ToggleStar(string Id) : PageEvent;

    public sealed record Reply(string Id, bool All) : PageEvent;

    public sealed record Forward(string Id) : PageEvent;

    /// <summary>One of the more-menu actions: markUnread, showOriginal, print, look, download, trash.</summary>
    public sealed record MessageAction(string Id, string Action) : PageEvent;

    public sealed record LoadImages(string Id) : PageEvent;

    public sealed record OpenDraft(string Id) : PageEvent;

    public sealed record Unsubscribe(string Id) : PageEvent;

    public sealed record CopyCode(string Code) : PageEvent;

    public sealed record OpenSignInLink(string MessageId) : PageEvent;

    public sealed record Unsnooze : PageEvent;

    public sealed record OpenAttachment(string MessageId, string AttachmentId) : PageEvent;

    public sealed record PreviewAttachment(string MessageId, string AttachmentId) : PageEvent;

    public sealed record SaveAll(string MessageId) : PageEvent;

    public sealed record CloseSummary : PageEvent;

    public sealed record SetUpAi : PageEvent;

    public sealed record Retry : PageEvent;

    /// <summary>A link the user clicked in a message (or the page itself).</summary>
    public sealed record Link(string Href) : PageEvent;

    public sealed record Key(ForwardedKey Chord) : PageEvent;

    public sealed record ReplyText(string Text) : PageEvent;

    public sealed record ReplyFocus(bool Focused) : PageEvent;

    public sealed record ReplyAllChanged(bool All) : PageEvent;

    public sealed record SendReply : PageEvent;

    public sealed record PopOut : PageEvent;

    public sealed record DraftWithAi : PageEvent;

    public sealed record Suggestion(string Text) : PageEvent;

    public sealed record MoreIdeas : PageEvent;

    public sealed record FromAccount(string Id) : PageEvent;

    private static readonly HashSet<string> MessageActions = ["markUnread", "showOriginal", "print", "look", "download", "trash"];

    /// <summary>Reads a page message (<c>{"gn":1,"t":"...", ...}</c>). Null for anything that is not one of the known messages.</summary>
    public static PageEvent? Parse(string json)
    {
        if (string.IsNullOrEmpty(json) || json.Length > MaxTextLength + 1024)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !Has(root, "gn", out var marker) || marker.ValueKind != JsonValueKind.Number
                || marker.GetInt32() != 1 || ReadText(root, "t") is not { } type)
            {
                return null;
            }

            return type switch
            {
                "ready" => new Ready(),
                "toggleOpen" => ReadId(root) is { } id ? new ToggleOpen(id) : null,
                "toggleDetails" => ReadId(root) is { } id ? new ToggleDetails(id) : null,
                "toggleQuote" => ReadId(root) is { } id ? new ToggleQuote(id) : null,
                "expandEarlier" => new ExpandEarlier(),
                "star" => ReadId(root) is { } id ? new ToggleStar(id) : null,
                "reply" => ReadId(root) is { } id ? new Reply(id, ReadFlag(root, "all")) : null,
                "forward" => ReadId(root) is { } id ? new Forward(id) : null,
                "action" => ReadId(root) is { } id && ReadText(root, "action") is { } action && MessageActions.Contains(action) ? new MessageAction(id, action) : null,
                "loadImages" => ReadId(root) is { } id ? new LoadImages(id) : null,
                "openDraft" => ReadId(root) is { } id ? new OpenDraft(id) : null,
                "unsubscribe" => ReadId(root) is { } id ? new Unsubscribe(id) : null,
                "copyCode" => ReadText(root, "code") is { Length: > 0 } code ? new CopyCode(code) : null,
                "openSignInLink" => ReadId(root) is { } id ? new OpenSignInLink(id) : null,
                "unsnooze" => new Unsnooze(),
                "openAttachment" => ReadId(root) is { } id && ReadText(root, "att") is { } att ? new OpenAttachment(id, att) : null,
                "previewAttachment" => ReadId(root) is { } id && ReadText(root, "att") is { } att ? new PreviewAttachment(id, att) : null,
                "saveAll" => ReadId(root) is { } id ? new SaveAll(id) : null,
                "closeSummary" => new CloseSummary(),
                "setupAi" => new SetUpAi(),
                "retry" => new Retry(),
                "link" => ReadText(root, "href") is { } href ? new Link(href) : null,
                "key" => ReadText(root, "key") is { Length: > 0 and <= 32 } key
                    ? new Key(new ForwardedKey(key, ReadFlag(root, "ctrl"), ReadFlag(root, "shift"), ReadFlag(root, "alt")))
                    : null,
                "replyText" => ReadText(root, "text") is { } text && text.Length <= MaxTextLength ? new ReplyText(text) : null,
                "replyFocus" => new ReplyFocus(ReadFlag(root, "focused")),
                "replyAll" => new ReplyAllChanged(ReadFlag(root, "all")),
                "send" => new SendReply(),
                "popOut" => new PopOut(),
                "draftWithAi" => new DraftWithAi(),
                "suggestion" => ReadText(root, "text") is { Length: > 0 } suggestion ? new Suggestion(suggestion) : null,
                "moreIdeas" => new MoreIdeas(),
                "from" => ReadId(root) is { } id ? new FromAccount(id) : null,
                _ => null,
            };
        }
        catch (JsonException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static bool Has(JsonElement root, string name, out JsonElement value) => root.TryGetProperty(name, out value);

    private static string? ReadText(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string? ReadId(JsonElement root) => ReadText(root, "id") is { Length: > 0 and <= 512 } id ? id : null;

    private static bool ReadFlag(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;
}
