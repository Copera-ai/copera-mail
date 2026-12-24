using GNative.App.Web;
using GNative.Core.Web;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.Web.WebView2.Core;

namespace GNative.App.Reader;

/// <summary>
/// Prints a conversation: a transient window holds a web view with the print document (<see cref="ConversationPrintDocument"/>),
/// which loads nothing from the network, and shows the system print dialog.
/// </summary>
internal static class ConversationPrinter
{
    public static async Task PrintAsync(ConversationContent content, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(content);
        var html = ConversationPrintDocument.Html(content, zone);
        var web = new WebView2();
        var window = new Window { Content = web, Title = "Print" };
        window.Activate();
        window.AppWindow.Hide();
        await web.EnsureCoreWebView2Async(await WebEnvironment.GetAsync());
        var core = web.CoreWebView2;
        // The document is ours and loads nothing: every request that is not data: is refused.
        core.Settings.AreDevToolsEnabled = false;
        core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, args) =>
        {
            if (!args.Request.Uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                args.Response = core.Environment.CreateWebResourceResponse(null, 403, "Blocked", "Content-Length: 0");
            }
        };
        var done = new TaskCompletionSource();
        core.NavigationCompleted += (_, _) => done.TrySetResult();
        web.NavigateToString(html);
        await done.Task;
        core.ShowPrintUI(CoreWebView2PrintDialogKind.System);
        // The dialog belongs to the web view: its window stays (hidden) until the next print or until the app ends.
        _window?.Close();
        _window = window;
    }

    private static Window? _window;
}
