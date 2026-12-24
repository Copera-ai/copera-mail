using GNative.App.Theming;
using GNative.Desktop.Auth;
using GNative.Desktop.Diagnostics;
using GNative.Desktop.Launch;
using GNative.Desktop.Services;
using Microsoft.UI.Xaml;

namespace GNative.App;

/// <summary>The application: registers the theme resources and opens the main window.</summary>
public partial class App : Application
{
    private readonly LaunchOptions _options;
    private MainWindow? _window;

    internal App(LaunchOptions options)
    {
        _options = options;
        Current = this;
        UnhandledException += (_, e) =>
        {
            Program.ReportCrash(e.Exception);
            e.Handled = false;
        };
        try
        {
            InitializeComponent();
        }
        catch (Exception exception)
        {
            Program.ReportCrash(exception);
            throw;
        }
    }

    public static new App? Current { get; private set; }

    internal void BringToFront() => _window?.DispatcherQueue.TryEnqueue(() => _window.BringToFront());

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        try
        {
            // Application.Resources cannot be read from the constructor (E_UNEXPECTED); the theme resources go in here,
            // before the first window so every {ThemeResource GN.*} resolves.
            ThemeResources.Install(Resources);
        }
        catch (Exception exception)
        {
            Program.ReportCrash(exception);
            throw;
        }

        _ = LaunchAsync();
    }

    /// <summary>Opens the store and the services (the real accounts), then the window. <c>--fixtures</c> skips the services.</summary>
    private async Task LaunchAsync()
    {
        try
        {
            LiveApp? live = null;
            if (!_options.Fixtures)
            {
                var root = _options.DataDirectory ?? AppPaths.ForCurrentUser().DataRoot;
                var dispatcher = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
                live = await LiveServices.CreateAsync(new LiveOptions
                {
                    Data = new DataLocations(root),
                    TokenStore = new FileTokenStore(Path.Combine(root, "tokens"), new DpapiTokenProtector()),
                    Protector = new DpapiBlobProtector(),
                    PostToUi = action => dispatcher.TryEnqueue(() => action()),
                    CopyText = text => dispatcher.TryEnqueue(() => MainWindow.CopyToClipboard(text)),
                });
            }

            _window = new MainWindow(_options, live);
            _window.Activate();
        }
        catch (Exception exception)
        {
            Program.ReportCrash(exception);
            Exit();
        }
    }
}
