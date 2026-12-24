using System.Text.Json;
using GNative.Core.Web;

namespace GNative.Desktop.Composer;

/// <summary>
/// The scripts the host runs in the editor page: the calls into <c>window.gnComposer</c> and the bridge shim. The editor files
/// are the Mac's, unchanged; the shim gives them the <c>webkit.messageHandlers</c> object they post to, on top of
/// <c>window.chrome.webview</c>.
/// </summary>
public static class ComposerScripts
{
    /// <summary>The functions of <c>window.gnComposer</c> the host may call.</summary>
    private static readonly HashSet<string> Functions =
    [
        "setContent", "focus", "focusStart", "exec", "setSignature", "aiBegin", "aiDraftChunk", "aiDraftFinish", "aiDraftCancel",
        "aiUndo", "aiRedo", "userText", "html", "plainText", "serialize",
    ];

    /// <summary>Makes <c>window.webkit.messageHandlers.gnComposer.postMessage(json)</c> deliver to the host.</summary>
    public const string BridgeShim = """
        (function () {
          if (window.webkit && window.webkit.messageHandlers && window.webkit.messageHandlers.gnComposer) return;
          window.webkit = { messageHandlers: { gnComposer: { postMessage: function (text) {
            try { window.chrome.webview.postMessage(String(text)); } catch (e) { /* no host: ignore */ }
          } } } };
        })();
        """;

    /// <summary>
    /// Ctrl+J asks for the AI bar like Cmd+J does on the Mac (the editor script only knows the meta key), and the keys the editor
    /// cannot use go to the app so its shortcuts keep working while the page has the focus.
    /// </summary>
    public const string WindowsKeys = """
        (function () {
          var editor = document.getElementById('editor'); if (!editor) return;
          editor.addEventListener('keydown', function (e) {
            if (e.ctrlKey && !e.metaKey && !e.shiftKey && !e.altKey && e.key.toLowerCase() === 'j') {
              e.preventDefault();
              window.chrome.webview.postMessage(JSON.stringify({ type: 'aiBar' }));
            }
          });
          document.addEventListener('keydown', function (e) {
            var k = e.key, ctrl = e.ctrlKey || e.metaKey;
            if (k === 'Control' || k === 'Shift' || k === 'Alt' || k === 'Meta' || e.isComposing) return;
            if (!(ctrl || e.altKey) || (ctrl && !e.shiftKey && !e.altKey && /^[abcijuvxyz]$/i.test(k))) return;
            window.chrome.webview.postMessage(JSON.stringify({ type: 'key', key: k, ctrl: ctrl, shift: e.shiftKey, alt: e.altKey }));
          }, true);
        })();
        """;

    /// <summary>
    /// A call into <c>window.gnComposer</c>; the arguments are JSON, so a quote or a script tag in an argument is only data.
    /// </summary>
    public static string Call(string function, params object?[] arguments)
    {
        ArgumentNullException.ThrowIfNull(function);
        if (!Functions.Contains(function))
        {
            throw new ArgumentException("Unknown editor function.", nameof(function));
        }

        var list = string.Join(", ", (arguments ?? []).Select(argument => JsonSerializer.Serialize(argument)));
        return $"window.gnComposer.{function}({list})";
    }

    /// <summary>Applies the theme as CSS variables on the page (only the validated hex values).</summary>
    public static string ApplyTheme(ComposerTheme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        var vars = JsonSerializer.Serialize(theme.Declarations);
        return $"(function(v){{for (var k in v) document.documentElement.style.setProperty(k, v[k]);}})({vars})";
    }

    /// <summary>The editor page: <c>composer.html</c> with <c>composer.css</c> inlined (the page's CSP allows inline style only).</summary>
    public static string Page(string composerHtml, string composerCss, string placeholder)
    {
        ArgumentNullException.ThrowIfNull(composerHtml);
        ArgumentNullException.ThrowIfNull(composerCss);
        ArgumentNullException.ThrowIfNull(placeholder);
        var safe = placeholder.Replace("&", "&amp;", StringComparison.Ordinal).Replace("\"", "&quot;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal);
        return composerHtml
            .Replace("/*GN_CSS*/", composerCss, StringComparison.Ordinal)
            .Replace("id=\"editor\"", $"id=\"editor\" data-placeholder=\"{safe}\"", StringComparison.Ordinal);
    }
}
