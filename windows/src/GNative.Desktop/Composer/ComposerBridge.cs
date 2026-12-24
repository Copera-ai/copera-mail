using System.Text.Json;
using System.Text.RegularExpressions;
using GNative.Core.Web;

namespace GNative.Desktop.Composer;

/// <summary>The editor's formatting state under the cursor (the <c>state</c> message).</summary>
public sealed record EditorFormatState
{
    public bool Bold { get; init; }

    public bool Italic { get; init; }

    public bool Underline { get; init; }

    public bool Strike { get; init; }

    public bool UnorderedList { get; init; }

    public bool OrderedList { get; init; }

    public bool Quote { get; init; }

    public bool Code { get; init; }

    public string Alignment { get; init; } = "left";

    public string? Link { get; init; }

    public bool SelectionIsCollapsed { get; init; } = true;
}

/// <summary>A message from <c>editor.js</c> (a JSON string posted through <c>window.chrome.webview</c>).</summary>
public abstract record ComposerBridgeMessage
{
    private ComposerBridgeMessage()
    {
    }

    public sealed record Ready : ComposerBridgeMessage;

    /// <summary>The user edited the body: schedule the draft.</summary>
    public sealed record Change : ComposerBridgeMessage;

    public sealed record Empty(bool IsEmpty) : ComposerBridgeMessage;

    public sealed record State(EditorFormatState Format) : ComposerBridgeMessage;

    /// <summary>Weight of the inline images, in bytes.</summary>
    public sealed record Images(long Bytes) : ComposerBridgeMessage;

    /// <summary>"/" in an empty body or Ctrl+J: the user wants the AI bar.</summary>
    public sealed record AiBar : ComposerBridgeMessage;

    /// <summary>A shortcut the editor cannot use (Ctrl+K, Ctrl+Enter, ...), forwarded so the window's shortcuts work while the page has the focus.</summary>
    public sealed record Key(GNative.Desktop.Reader.ForwardedKey Chord) : ComposerBridgeMessage;

    /// <summary>Null for anything that is not one of the seven known messages: a page cannot make the app do more.</summary>
    public static ComposerBridgeMessage? Parse(string? body)
    {
        if (string.IsNullOrEmpty(body))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || Str(root, "type") is not { } type)
            {
                return null;
            }

            switch (type)
            {
                case "ready":
                    return new Ready();
                case "aiBar":
                    return new AiBar();
                case "change":
                    return new Change();
                case "key":
                    return Str(root, "key") is { Length: > 0 and <= 32 } key
                        ? new Key(new GNative.Desktop.Reader.ForwardedKey(key, Flag(root, "ctrl", false), Flag(root, "shift", false), Flag(root, "alt", false)))
                        : null;
                case "empty":
                    return root.TryGetProperty("empty", out var empty) && empty.ValueKind is JsonValueKind.True or JsonValueKind.False
                        ? new Empty(empty.GetBoolean())
                        : null;
                case "images":
                    return root.TryGetProperty("bytes", out var bytes) && bytes.ValueKind == JsonValueKind.Number
                        ? new Images(Math.Max((long)bytes.GetDouble(), 0))
                        : null;
                case "state":
                    return root.TryGetProperty("state", out var raw) && raw.ValueKind == JsonValueKind.Object ? new State(ReadFormat(raw)) : null;
                default:
                    return null;
            }
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static EditorFormatState ReadFormat(JsonElement raw) => new()
    {
        Bold = Flag(raw, "bold", false),
        Italic = Flag(raw, "italic", false),
        Underline = Flag(raw, "underline", false),
        Strike = Flag(raw, "strike", false),
        UnorderedList = Flag(raw, "ul", false),
        OrderedList = Flag(raw, "ol", false),
        Quote = Flag(raw, "quote", false),
        Code = Flag(raw, "code", false),
        Alignment = Str(raw, "align") ?? "left",
        Link = Str(raw, "link"),
        SelectionIsCollapsed = Flag(raw, "collapsed", true),
    };

    private static string? Str(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool Flag(JsonElement element, string name, bool fallback) =>
        element.TryGetProperty(name, out var value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : fallback;
}

/// <summary>Editor commands (<c>window.gnComposer.exec(name, argument)</c>).</summary>
public enum EditorCommand
{
    Bold,
    Italic,
    Underline,
    Strike,
    Ul,
    Ol,
    Link,
    RemoveFormat,
    Undo,
    Redo,
    InsertText,
    InsertHtml,
    Bigger,
    Smaller,
    DashedList,
    Indent,
    Outdent,
    QuoteIncrease,
    QuoteDecrease,
    Code,
    CodeBlock,
}

public static class EditorCommands
{
    /// <summary>The name <c>editor.js</c> knows the command by.</summary>
    public static string Wire(this EditorCommand command) => command switch
    {
        EditorCommand.Bold => "bold",
        EditorCommand.Italic => "italic",
        EditorCommand.Underline => "underline",
        EditorCommand.Strike => "strike",
        EditorCommand.Ul => "ul",
        EditorCommand.Ol => "ol",
        EditorCommand.Link => "link",
        EditorCommand.RemoveFormat => "removeFormat",
        EditorCommand.Undo => "undo",
        EditorCommand.Redo => "redo",
        EditorCommand.InsertText => "insertText",
        EditorCommand.InsertHtml => "insertHTML",
        EditorCommand.Bigger => "bigger",
        EditorCommand.Smaller => "smaller",
        EditorCommand.DashedList => "dashedList",
        EditorCommand.Indent => "indent",
        EditorCommand.Outdent => "outdent",
        EditorCommand.QuoteIncrease => "quoteIncrease",
        EditorCommand.QuoteDecrease => "quoteDecrease",
        EditorCommand.Code => "code",
        EditorCommand.CodeBlock => "codeBlock",
        _ => throw new ArgumentOutOfRangeException(nameof(command)),
    };
}

/// <summary>Colours the editor page uses, as <c>#rrggbb</c> strings (design tokens, filled by the app for the appearance).</summary>
public sealed partial record ComposerTheme(string Text, string Background, string Muted, string Rule, string Link, bool IsDark)
{
    /// <summary>Declarations for the page's <c>:root</c> (only hex strings are accepted, nothing else reaches the page).</summary>
    public IReadOnlyDictionary<string, string> Declarations
    {
        get
        {
            var values = new Dictionary<string, string>
            {
                ["--gn-text"] = Text,
                ["--gn-background"] = Background,
                ["--gn-muted"] = Muted,
                ["--gn-rule"] = Rule,
                ["--gn-link"] = Link,
            };
            return values.Where(pair => IsHex(pair.Value)).ToDictionary(pair => pair.Key, pair => pair.Value);
        }
    }

    public static bool IsHex(string text) => text is not null && HexPattern().IsMatch(text);

    [GeneratedRegex("^#[0-9a-fA-F]{6}$", RegexOptions.None, matchTimeoutMilliseconds: 200)]
    private static partial Regex HexPattern();
}

/// <summary>How the app asks <c>serializer.js</c> for the final HTML.</summary>
public sealed record SerializeOptions(string? SignatureHtml = null, bool SignatureAfterQuote = false);
