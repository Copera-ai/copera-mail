using GNative.App.Theming;
using GNative.App.Web;
using GNative.Core.Web;
using GNative.Desktop.Composer;
using GNative.Desktop.Design;
using GNative.Desktop.Reader;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

namespace GNative.App.Composer;

/// <summary>
/// The editor page in a WebView2. The page is the Mac's <c>web/composer</c> (unchanged): its own CSP blocks any script of a quoted
/// message; the editor scripts are run by the app after the document is ready, which the CSP does not apply to. The page can post
/// only through the <c>gnComposer</c> shim, and the app reads only the seven messages of <see cref="ComposerBridgeMessage"/>.
/// </summary>
internal sealed class ComposerEditorView : Grid, IScriptHost
{
    private readonly WebView2 _web = new();
    private readonly string _placeholder;
    private readonly string _page;
    private WebSurface? _surface;

    public ComposerEditorView(string placeholder)
    {
        _placeholder = placeholder;
        var folder = Path.Combine(AppContext.BaseDirectory, "web", "composer");
        _page = ComposerScripts.Page(
            File.ReadAllText(Path.Combine(folder, "composer.html")),
            File.ReadAllText(Path.Combine(folder, "composer.css")),
            placeholder);
        Controller = new ComposerEditorController(this);
        Children.Add(_web);
        Loaded += async (_, _) => await InitializeAsync();
        ActualThemeChanged += (_, _) =>
        {
            ApplyBackground();
            Controller.ApplyTheme(ThemeFor(ThemeResources.ThemeOf(ActualTheme)));
        };
    }

    public ComposerEditorController Controller { get; }

    public static ComposerTheme ThemeFor(GnTheme theme) => new(
        GnToken.Text.Hex(theme),
        GnToken.BgSurface.Hex(theme),
        GnToken.Text3.Hex(theme),
        GnToken.Border.Hex(theme),
        GnToken.AccN.Hex(theme),
        theme == GnTheme.Dark);

    public Task<string?> ExecuteAsync(string script) =>
        _web.CoreWebView2 is { } core ? ExecuteCoreAsync(core, script) : Task.FromResult<string?>(null);

    private static async Task<string?> ExecuteCoreAsync(CoreWebView2 core, string script) => await core.ExecuteScriptAsync(script);

    /// <summary>The page's address inside the app's origin.</summary>
    private static string PageUrl => $"{GNScheme.Name}://{GNScheme.Host}/t/1";

    private void ApplyBackground() => _web.DefaultBackgroundColor = ThemeResources.Color(GnToken.BgSurface, ActualTheme);

    private async Task InitializeAsync()
    {
        if (_surface is not null)
        {
            return;
        }

        ApplyBackground();
        Controller.ApplyTheme(ThemeFor(ThemeResources.ThemeOf(ActualTheme)));
        await _web.EnsureCoreWebView2Async(await WebEnvironment.GetAsync());
        var core = _web.CoreWebView2;
        _surface = WebSurface.Attach(core, new WebSurfaceOptions
        {
            Respond = Respond,
            OnLink = decision =>
            {
                if (decision.Action == NavigationAction.OpenExternally && decision.Url is { } url)
                {
                    ExternalLauncher.Open(url);
                }
            },
            EditingMenu = true,
        });
        core.WebMessageReceived += (_, args) => Controller.Receive(args.TryGetWebMessageAsString());
        core.DOMContentLoaded += async (_, _) => await RunEditorScriptsAsync(core);
        _surface.Navigate(PageUrl);
    }

    private async Task RunEditorScriptsAsync(CoreWebView2 core)
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "web", "composer");
        await core.ExecuteScriptAsync(ComposerScripts.BridgeShim);
        await core.ExecuteScriptAsync(await File.ReadAllTextAsync(Path.Combine(folder, "serializer.js")));
        await core.ExecuteScriptAsync(await File.ReadAllTextAsync(Path.Combine(folder, "editor.js")));
        await core.ExecuteScriptAsync(ComposerScripts.WindowsKeys);
    }

    private MessageResponse? Respond(string url)
    {
        if (GNScheme.Parse(url) is not ThreadRoute)
        {
            return null;
        }

        var headers = new Dictionary<string, string>(ContentSecurity.CommonHeaders(), StringComparer.Ordinal)
        {
            ["Content-Type"] = "text/html; charset=utf-8",
            ["Content-Security-Policy"] = HostSecurity.ComposerPageCsp,
        };
        return new MessageResponse(200, headers, System.Text.Encoding.UTF8.GetBytes(_page));
    }

    public string Placeholder => _placeholder;

    /// <summary>For the self-test: runs a script in the page and returns its JSON result.</summary>
    public Task<string> EvaluateAsync(string script) => _web.CoreWebView2 is { } core ? core.ExecuteScriptAsync(script).AsTask() : Task.FromResult("null");

    public WebView2 Web => _web;
}
