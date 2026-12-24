using System.Text.Json;
using GNative.Core.Web;

namespace GNative.Desktop.Composer;

/// <summary>Runs a script in the editor page and returns its JSON-encoded result (what <c>ExecuteScriptAsync</c> gives).</summary>
public interface IScriptHost
{
    Task<string?> ExecuteAsync(string script);
}

/// <summary>What the composer asks of the editor page (the Mac's <c>ComposerEditorController</c>).</summary>
public interface IComposerEditor
{
    event Action Changed;

    event Action<bool> EmptyChanged;

    event Action<EditorFormatState> FormatChanged;

    event Action<long> ImageBytesChanged;

    event Action AiBarRequested;

    event Action<GNative.Desktop.Reader.ForwardedKey> KeyForwarded;

    void SetContent(string html);

    void Focus();

    void FocusStart();

    void Exec(EditorCommand command, string? argument = null);

    void SetSignature(string html, bool dashes = true, bool beforeQuote = true);

    void InsertHtml(string html);

    Task<string> AiBeginAsync(bool refine);

    void AiDraftChunk(string text);

    Task<bool> AiDraftFinishAsync();

    void AiDraftCancel();

    Task<bool> AiUndoAsync();

    Task<bool> AiRedoAsync();

    Task<string> UserTextAsync();

    Task<string> HtmlAsync();

    Task<string> PlainTextAsync();

    Task<string> SerializeAsync(SerializeOptions? options = null);

    void ApplyTheme(ComposerTheme theme);
}

/// <summary>
/// The editor over a script host. Calls made before the page said <c>ready</c> wait for it, and all calls run in the order they
/// were made, so "set the content, then the signature" cannot swap.
/// </summary>
public sealed class ComposerEditorController : IComposerEditor
{
    private readonly IScriptHost _host;
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task _tail = Task.CompletedTask;
    private ComposerTheme? _theme;

    public ComposerEditorController(IScriptHost host, ComposerTheme? theme = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        _host = host;
        _theme = theme;
    }

    public event Action Changed = static () => { };

    public event Action<bool> EmptyChanged = static _ => { };

    public event Action<EditorFormatState> FormatChanged = static _ => { };

    public event Action<long> ImageBytesChanged = static _ => { };

    public event Action AiBarRequested = static () => { };

    public event Action<GNative.Desktop.Reader.ForwardedKey> KeyForwarded = static _ => { };

    public event Action Ready = static () => { };

    public bool IsReady => _ready.Task.IsCompleted;

    public EditorFormatState Format { get; private set; } = new();

    /// <summary>A message the page posted (the raw JSON string). Anything unknown is ignored.</summary>
    public void Receive(string? body)
    {
        switch (ComposerBridgeMessage.Parse(body))
        {
            case ComposerBridgeMessage.Ready:
                if (_theme is { } theme)
                {
                    _ = Run(ComposerScripts.ApplyTheme(theme));
                }

                _ready.TrySetResult();
                Ready();
                break;
            case ComposerBridgeMessage.Change:
                Changed();
                break;
            case ComposerBridgeMessage.Empty empty:
                EmptyChanged(empty.IsEmpty);
                break;
            case ComposerBridgeMessage.State state:
                Format = state.Format;
                FormatChanged(state.Format);
                break;
            case ComposerBridgeMessage.Images images:
                ImageBytesChanged(images.Bytes);
                break;
            case ComposerBridgeMessage.AiBar:
                AiBarRequested();
                break;
            case ComposerBridgeMessage.Key key:
                KeyForwarded(key.Chord);
                break;
            default:
                break;
        }
    }

    public void ApplyTheme(ComposerTheme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        _theme = theme;
        if (IsReady)
        {
            _ = Run(ComposerScripts.ApplyTheme(theme));
        }
    }

    public void SetContent(string html) => Fire("setContent", html);

    public void Focus() => Fire("focus");

    public void FocusStart() => Fire("focusStart");

    public void Exec(EditorCommand command, string? argument = null) =>
        Fire("exec", argument is null ? [command.Wire()] : [command.Wire(), argument]);

    public void SetSignature(string html, bool dashes = true, bool beforeQuote = true) => Fire("setSignature", html, dashes, beforeQuote);

    public void InsertHtml(string html) => Exec(EditorCommand.InsertHtml, html);

    public async Task<string> AiBeginAsync(bool refine) => Text(await Value("aiBegin", refine).ConfigureAwait(true));

    public void AiDraftChunk(string text) => Fire("aiDraftChunk", text);

    public async Task<bool> AiDraftFinishAsync() => Flag(await Value("aiDraftFinish").ConfigureAwait(true));

    public void AiDraftCancel() => Fire("aiDraftCancel");

    public async Task<bool> AiUndoAsync() => Flag(await Value("aiUndo").ConfigureAwait(true));

    public async Task<bool> AiRedoAsync() => Flag(await Value("aiRedo").ConfigureAwait(true));

    public async Task<string> UserTextAsync() => Text(await Value("userText").ConfigureAwait(true));

    public async Task<string> HtmlAsync() => Text(await Value("html").ConfigureAwait(true));

    public async Task<string> PlainTextAsync() => Text(await Value("plainText").ConfigureAwait(true));

    public async Task<string> SerializeAsync(SerializeOptions? options = null)
    {
        options ??= new SerializeOptions();
        var arguments = new Dictionary<string, object?> { ["signatureAfterQuote"] = options.SignatureAfterQuote };
        if (options.SignatureHtml is { } signature)
        {
            arguments["signature"] = signature;
        }

        return Text(await Value("serialize", arguments).ConfigureAwait(true));
    }

    private void Fire(string function, params object?[] arguments) => _ = Run(ComposerScripts.Call(function, arguments));

    private Task<string?> Value(string function, params object?[] arguments) => Run(ComposerScripts.Call(function, arguments));

    private Task<string?> Run(string script)
    {
        var task = RunAfter(_tail, script);
        _tail = task;
        return task;
    }

    private async Task<string?> RunAfter(Task previous, string script)
    {
        try
        {
            await previous.ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // An earlier call failing does not stop the later ones.
        }

        await _ready.Task.ConfigureAwait(true);
        try
        {
            return await _host.ExecuteAsync(script).ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            // The page is gone (the window closed): there is nothing to run the call on.
            return null;
        }
    }

    private static string Text(string? json)
    {
        if (json is null)
        {
            return string.Empty;
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.String ? document.RootElement.GetString() ?? string.Empty : string.Empty;
        }
        catch (JsonException)
        {
            return string.Empty;
        }
    }

    private static bool Flag(string? json) => json is "true";
}
