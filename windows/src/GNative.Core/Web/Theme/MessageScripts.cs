namespace GNative.Core.Web;

/// <summary>Scripts the host injects into a message view next to <see cref="MessageContrastScript"/>.</summary>
public static class MessageScripts
{
    /// <summary>
    /// Reports the body height (CSS pixels, a number) to the host through <c>window.chrome.webview.postMessage</c> whenever it
    /// changes: each message body is as tall as its content and lives inside the conversation's own scroll viewer. This is the
    /// Mac script with the bridge call changed from <c>webkit.messageHandlers</c> to <c>chrome.webview</c>.
    /// </summary>
    public const string HeightScript = """
(function () {
  var last = -1;
  function report() {
    var h = Math.ceil(document.body.getBoundingClientRect().height);
    if (h !== last) { last = h; window.chrome.webview.postMessage(h); }
  }
  new ResizeObserver(report).observe(document.body);
  window.addEventListener('load', report);
  report();
})();
""";
}
