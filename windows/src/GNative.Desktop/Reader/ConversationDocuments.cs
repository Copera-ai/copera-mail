using GNative.Core.Web;

namespace GNative.Desktop.Reader;

/// <summary>The document behind one message frame: what it was built from, its revision and its remote-content mode.</summary>
public sealed record MessageSlot(
    int Index,
    string MessageId,
    int Revision,
    MessageDocument Document,
    RemoteContent Remote,
    IReadOnlyDictionary<string, InlineResource> Inline);

/// <summary>
/// Builds and serves the documents of the open messages of one conversation (the reader's pure answer logic; the WebView2 handler
/// only forwards to <see cref="Respond"/>). A new conversation gets a new generation so a late request of the old one is a 404.
/// </summary>
public sealed class ConversationDocuments
{
    private readonly Dictionary<int, MessageSlot> _slots = [];
    private readonly Dictionary<int, LoadKey> _keys = [];
    private int _revision;

    public int Generation { get; private set; } = 1;

    /// <summary>A different conversation: documents of the old one stop being served.</summary>
    public void Reset()
    {
        Generation++;
        _slots.Clear();
        _keys.Clear();
    }

    public MessageSlot? Slot(int index) => _slots.GetValueOrDefault(index);

    public void Release(int index)
    {
        _slots.Remove(index);
        _keys.Remove(index);
    }

    /// <summary>The document of an open message; it is rebuilt (new revision) only when something it depends on changed.</summary>
    public MessageSlot Prepare(ConversationViewModel model, ConversationMessage message, int index, MessageAppearance appearance)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(appearance);
        var remote = model.RemoteContentFor(message.Id);
        var darkMode = model.DarkModeFor(message.Id);
        var quote = model.QuoteOpen.Contains(message.Id);
        var key = new LoadKey(message.Id, remote, appearance.IsDark, darkMode, quote, message.IsLoadingBody, message.Html?.Length ?? -1, message.PlainText.Length, message.Inline.Count);
        if (_slots.TryGetValue(index, out var existing) && _keys[index] == key)
        {
            return existing;
        }

        var html = quote && message.Html is { } body ? body + (message.QuotedHtml ?? string.Empty) : message.Html;
        var text = quote ? message.PlainText + (message.QuotedText ?? string.Empty) : message.PlainText;
        var document = MessageDocument.Build(
            html,
            text,
            new HashSet<string>(message.Inline.Keys, StringComparer.Ordinal),
            Generation,
            index,
            appearance with { DarkMode = darkMode },
            model.ReadingPreferences().PreventTracking);
        model.SetPaper(document.UsesPaper, message.Id);
        var slot = new MessageSlot(index, message.Id, ++_revision, document, remote, message.Inline);
        _slots[index] = slot;
        _keys[index] = key;
        return slot;
    }

    /// <summary>Answers a URL of the host other than the conversation page itself (that one is the host's).</summary>
    public MessageResponse Respond(string url)
    {
        ArgumentNullException.ThrowIfNull(url);
        var served = GNScheme.Parse(url) switch
        {
            MessageRoute route when route.Generation == Generation => _slots.GetValueOrDefault(route.Index),
            CidRoute route when route.Generation == Generation => _slots.GetValueOrDefault(route.Index),
            _ => null,
        };
        return MessageResponder.Respond(
            url, served is null ? null : new ServedMessage(Generation, served.Index, served.Document, served.Inline, served.Remote));
    }

    private sealed record LoadKey(string Id, RemoteContent Remote, bool Dark, MessageDarkMode DarkMode, bool Quote, bool Loading, int HtmlLength, int TextLength, int InlineCount);
}
