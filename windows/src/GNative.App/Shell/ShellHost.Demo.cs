using GNative.Core.Preferences;
using GNative.Core.Mail;
using GNative.Desktop.Mail;
using GNative.Desktop.Shell;

namespace GNative.App.Shell;

internal sealed partial class ShellHost
{
    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _demoTimer;

    /// <summary>
    /// <c>--shell-demo hud-code | hud-link | hud-notice | tray | toast | go-to-folder</c>: shows one piece of the shell, with fictitious data,
    /// a moment after the window opens (screenshots and rehearsals; <c>win run</c> cannot click the tray before the app is up).
    /// </summary>
    private void RunDemoIfRequested()
    {
        var arguments = _options.Unrecognized;
        var at = arguments.ToList().IndexOf("--shell-demo");
        if (at < 0 || at + 1 >= arguments.Count)
        {
            return;
        }

        var demo = arguments[at + 1];
        // Kept in a field: a timer nobody references is collected before it ticks.
        var timer = _demoTimer = _dispatcher.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(4000);
        timer.IsRepeating = false;
        timer.Tick += (_, _) => Demo(demo);
        timer.Start();
    }

    private void Demo(string name)
    {
        var account = FixtureMailSource.Nodo;
        var now = DateTimeOffset.UtcNow;
        var code = new LoginCodeArrival(account, "demo-1", "demo-m1", "GitHub", new LoginCodeKind.Code("482913"), now, "noreply@github.example");
        var link = new LoginCodeArrival(account, "demo-2", "demo-m2", "Notion", new LoginCodeKind.Link(new Uri("https://login.notion.example/magic")), now.AddMinutes(-1));
        switch (name)
        {
            case "hud-code":
                ShowHud(Integration.ContentFor(code), code);
                break;
            case "hud-link":
                ShowHud(Integration.ContentFor(link), link);
                break;
            case "hud-notice":
                Integration.ShowSentLate(account);
                break;
            case "tray":
                Integration.OnLoginCodeForDemo(code);
                Integration.OnLoginCodeForDemo(link);
                var area = Microsoft.UI.Windowing.DisplayArea.Primary.WorkArea;
                ToggleTrayMenu(area.X + area.Width - 120, area.Y + area.Height + 10);
                break;
            case "toast":
                var note = new MailNotification(
                    "demo-note", "Tom\u00e1s Rey", "Q1 roadmap: your cut by Tuesday", new NotificationPayload(account, "INBOX", "demo-thread"), HasCode: false);
                _ = _toasts.PostAsync(note);
                break;
            case "go-to-folder":
                OpenGoToFolder();
                break;
            default:
                break;
        }
    }

    private void ShowHud(HudContent content, LoginCodeArrival arrival) =>
        Hud.Show(content, Settings.Current.HudPosition, Settings.Current.HudOffset, () => Integration.Activate(arrival));
}
