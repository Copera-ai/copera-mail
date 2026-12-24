using GNative.Core.Web;
using Microsoft.Web.WebView2.Core;
using Windows.Storage.Streams;

namespace GNative.App.Web;

/// <summary>What one web view is allowed to do. Everything not listed here is refused.</summary>
internal sealed class WebSurfaceOptions
{
    /// <summary>Answers a request for <c>x-gn://app/...</c>; null is a 404.</summary>
    public required Func<string, MessageResponse?> Respond { get; init; }

    /// <summary>The network rules for everything that is not <c>x-gn</c>; null refuses all of it (pages that load nothing remote).</summary>
    public Func<RemoteRequestPolicy?> RemotePolicy { get; init; } = static () => null;

    /// <summary>An address the page asked to open (a link): the host decides, always through <see cref="NavigationPolicy"/>.</summary>
    public Action<NavigationDecision> OnLink { get; init; } = static _ => { };

    /// <summary>The editor needs cut, copy, paste and spelling in its context menu; the reader only copy.</summary>
    public bool EditingMenu { get; init; }
}

/// <summary>
/// Locks a <see cref="CoreWebView2"/> down: scripts of the app only, every request through <c>WebResourceRequested</c>, every
/// navigation through <see cref="NavigationPolicy"/>, no permissions, no downloads, no DevTools, no browser shortcuts.
/// </summary>
internal sealed class WebSurface
{
    private readonly CoreWebView2 _core;

    /// <summary>Test hook: the self-test harness sets it to see navigations and requests (kind and scheme only, never page content).</summary>
    internal static Action<string>? Trace { get; set; }
    private readonly WebSurfaceOptions _options;
    private readonly HashSet<string> _expected = new(StringComparer.Ordinal) { "about:blank" };

    private WebSurface(CoreWebView2 core, WebSurfaceOptions options)
    {
        _core = core;
        _options = options;
    }

    public static WebSurface Attach(CoreWebView2 core, WebSurfaceOptions options)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(options);
        var surface = new WebSurface(core, options);
        surface.Harden();
        return surface;
    }

    /// <summary>Navigates to a page of ours; the navigation is expected, so it is not treated as a link click.</summary>
    public void Navigate(string url)
    {
        _expected.Add(url);
        _core.Navigate(WebOrigin.ToWeb(url));
    }

    private void Harden()
    {
        var settings = _core.Settings;
        settings.IsScriptEnabled = true; // the page's own scripts are stopped by the CSP; ours run (see the page headers)
        settings.AreDevToolsEnabled = false;
        settings.AreBrowserAcceleratorKeysEnabled = false;
        settings.IsStatusBarEnabled = false;
        settings.IsZoomControlEnabled = false;
        settings.IsPasswordAutosaveEnabled = false;
        settings.IsGeneralAutofillEnabled = false;
        settings.IsBuiltInErrorPageEnabled = false;
        settings.IsSwipeNavigationEnabled = false;
        settings.AreDefaultScriptDialogsEnabled = false;
        settings.AreHostObjectsAllowed = false;

        _core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        // The app origin is https://gn.invalid (see WebOrigin); "*" already covers it, this names it for readers of the code.
        _core.AddWebResourceRequestedFilter(WebOrigin.Web + "/*", CoreWebView2WebResourceContext.All);
        _core.WebResourceRequested += OnRequest;
        _core.NavigationStarting += (_, args) =>
        {
            args.Cancel = !Allow(WebOrigin.ToApp(args.Uri));
            Trace?.Invoke($"nav {(args.Cancel ? "cancel" : "ok")} {Short(args.Uri)}");
        };
        _core.NavigationCompleted += (_, args) => Trace?.Invoke($"done {args.IsSuccess} {args.WebErrorStatus}");
        _core.FrameNavigationStarting += (_, args) => args.Cancel = NavigationPolicy.Decide(WebOrigin.ToApp(args.Uri), NavigationKind.Other).Action != NavigationAction.Allow;
        _core.NewWindowRequested += (_, args) =>
        {
            args.Handled = true;
            _options.OnLink(NavigationPolicy.Decide(args.Uri, NavigationKind.LinkActivated));
        };
        _core.PermissionRequested += (_, args) => args.State = CoreWebView2PermissionState.Deny;
        _core.DownloadStarting += (_, args) =>
        {
            args.Cancel = true;
            args.Handled = true;
        };
        _core.ContextMenuRequested += OnContextMenu;
    }

    private bool Allow(string uri)
    {
        if (_expected.Contains(uri))
        {
            return true;
        }

        // Anything else is a link or a script trying to leave the page: it goes to the policy and never loads here.
        _options.OnLink(NavigationPolicy.Decide(uri, NavigationKind.LinkActivated));
        return false;
    }

    private void OnRequest(CoreWebView2 sender, CoreWebView2WebResourceRequestedEventArgs args)
    {
        var url = args.Request.Uri;
        Trace?.Invoke($"req {args.ResourceContext} {Short(url)}");
        if (WebOrigin.IsWeb(url))
        {
            var response = _options.Respond(WebOrigin.ToApp(url)) ?? MessageResponderNotFound();
            args.Response = Build(sender, response);
            return;
        }

        if (url.StartsWith("data:", StringComparison.OrdinalIgnoreCase) || url.StartsWith("blob:", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var policy = _options.RemotePolicy();
        if (policy is null || policy.ShouldBlock(url, KindOf(args.ResourceContext)))
        {
            args.Response = sender.Environment.CreateWebResourceResponse(null, 403, "Blocked", "Content-Length: 0");
        }
    }

    private static string Short(string url) => url.Length > 60 ? url[..60] : url;

    private static MessageResponse MessageResponderNotFound() => MessageResponder.Respond("x-gn://app/none", null);

    private static CoreWebView2WebResourceResponse Build(CoreWebView2 sender, MessageResponse response)
    {
        var headers = string.Concat(response.Headers.Select(pair => $"{pair.Key}: {WebOrigin.ToWebText(pair.Value)}\r\n"));
        var isHtml = response.Headers.TryGetValue("Content-Type", out var type) && type.StartsWith("text/html", StringComparison.OrdinalIgnoreCase);
        var body = isHtml ? System.Text.Encoding.UTF8.GetBytes(WebOrigin.ToWebText(System.Text.Encoding.UTF8.GetString(response.Body.Span))) : response.Body.ToArray();
        var stream = new InMemoryRandomAccessStream();
        var writer = new DataWriter(stream);
        writer.WriteBytes(body);
        writer.StoreAsync().AsTask().GetAwaiter().GetResult();
        writer.DetachStream();
        stream.Seek(0);
        return sender.Environment.CreateWebResourceResponse(stream, response.Status, response.Status == 200 ? "OK" : "Not Found", headers);
    }

    public static ResourceKind KindOf(CoreWebView2WebResourceContext context) => context switch
    {
        CoreWebView2WebResourceContext.Document => ResourceKind.Document,
        CoreWebView2WebResourceContext.Stylesheet => ResourceKind.StyleSheet,
        CoreWebView2WebResourceContext.Image => ResourceKind.Image,
        CoreWebView2WebResourceContext.Media => ResourceKind.Media,
        CoreWebView2WebResourceContext.Font => ResourceKind.Font,
        CoreWebView2WebResourceContext.Script => ResourceKind.Script,
        CoreWebView2WebResourceContext.XmlHttpRequest => ResourceKind.Raw,
        CoreWebView2WebResourceContext.Fetch => ResourceKind.Fetch,
        CoreWebView2WebResourceContext.Ping => ResourceKind.Ping,
        CoreWebView2WebResourceContext.Websocket => ResourceKind.WebSocket,
        _ => ResourceKind.Other,
    };

    private static readonly string[] ForbiddenMenuItems =
    [
        "back", "forward", "reload", "saveAs", "print", "share", "webCapture", "inspectElement", "saveImageAs", "openLinkInNewWindow",
        "openLinkInNewTab", "viewSource", "copyImageLocation", "copyImage", "copyVideoFrame", "saveVideoAs", "saveAudioAs", "searchWeb",
        "emoji", "saveLinkAs", "openLinkInNewWindow", "createQrCode", "smartScreen",
    ];

    private void OnContextMenu(CoreWebView2 sender, CoreWebView2ContextMenuRequestedEventArgs args)
    {
        for (var i = args.MenuItems.Count - 1; i >= 0; i--)
        {
            var item = args.MenuItems[i];
            if (ForbiddenMenuItems.Any(name => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase))
                || (!_options.EditingMenu && item.Name is "cut" or "paste" or "pasteAsPlainText" or "undo" or "redo"))
            {
                args.MenuItems.RemoveAt(i);
            }
        }
    }
}
