using GNative.Core.AI;
using GNative.Core.Auth;
using GNative.Core.Avatar;
using GNative.Core.Gmail;
using GNative.Core.Mail;
using GNative.Core.Preferences;
using GNative.Core.Push;
using GNative.Core.Store;
using GNative.Core.Sync;
using GNative.Desktop.Auth;
using GNative.Desktop.Diagnostics;
using GNative.Desktop.Settings;
using GNative.Desktop.Shell;
using GNative.Desktop.Views;

namespace GNative.Desktop.Services;

/// <summary>
/// Where each file of the app lives under <c>%LOCALAPPDATA%\gnative Data\</c> (never <c>%LOCALAPPDATA%\gnative</c>, which is the install
/// folder the updater empties).
/// </summary>
public sealed record DataLocations(string Root)
{
    public string Database => Path.Combine(Root, "mail.sqlite");

    public string Blobs => Path.Combine(Root, "blobs");

    public string Avatars => Path.Combine(Root, "avatars");

    public string TrustedSenders => Path.Combine(Root, "trusted-senders.json");

    public string DeviceId => Path.Combine(Root, "device-id");

    public string Preferences => Path.Combine(Root, "preferences.json");

    public string AiKeys => Path.Combine(Root, "ai-keys");

    public string Views => Path.Combine(Root, "views.json");

    public static DataLocations ForCurrentUser() => new(AppPaths.ForCurrentUser().DataRoot);
}

/// <summary>The Windows-only pieces and the environment of a live app. Tests pass fakes; the app passes the real ones.</summary>
public sealed class LiveOptions
{
    public required DataLocations Data { get; init; }

    public required ITokenStore TokenStore { get; init; }

    public required IBlobProtector Protector { get; init; }

    /// <summary>Runs an action on the UI thread.</summary>
    public required Action<Action> PostToUi { get; init; }

    public Func<Uri, Task> OpenBrowser { get; init; } = static address => SystemBrowser.OpenAsync(address);

    public INotificationCenter NotificationCenter { get; init; } = new NoNotifications();

    public IBadgeSink Badge { get; init; } = new NoBadge();

    public Action<string> CopyText { get; init; } = static _ => { };

    /// <summary>The environment variables the OAuth client and the push topic are read from (null reads the process's).</summary>
    public IReadOnlyDictionary<string, string>? Environment { get; init; }

    /// <summary>The OAuth client file (null: <c>%USERPROFILE%\.config\gnative\oauth-client.json</c>).</summary>
    public string? OAuthClientFile { get; init; }

    public bool MonitorSystem { get; init; } = true;

    public TimeProvider Time { get; init; } = TimeProvider.System;

    public SyncConfig? SyncConfig { get; init; }

    public IPushTransport? PushTransport { get; init; }

    public bool ShowSenderLogos { get; init; } = true;
}

/// <summary>Everything the live window needs, built once.</summary>
public sealed class LiveApp : IAsyncDisposable
{
    internal LiveApp(
        AppServices services,
        LiveMailSource source,
        PreferencesStore preferences,
        AccountColorStore colors,
        AccountViewStore views,
        SettingsServices settings,
        ForwardingNotificationCenter notifications,
        string? startupProblem,
        LiveReaderServices reader)
    {
        Reader = reader;
        Services = services;
        Source = source;
        Preferences = preferences;
        Colors = colors;
        Views = views;
        Settings = settings;
        Notifications = notifications;
        StartupProblem = startupProblem;
    }

    public AppServices Services { get; }

    public LiveMailSource Source { get; }

    public PreferencesStore Preferences { get; }

    public AccountColorStore Colors { get; }

    public AccountViewStore Views { get; }

    public SettingsServices Settings { get; }

    /// <summary>The services post through it; the window points it at the shell's notification centre once the shell exists.</summary>
    public ForwardingNotificationCenter Notifications { get; }

    /// <summary>What the reader and the composer are made of: the conversation provider, the send backend, contacts and AI.</summary>
    public LiveReaderServices Reader { get; }

    /// <summary>Why the app cannot sign in (no OAuth client configured), or null. The mailbox of accounts already signed in still works.</summary>
    public string? StartupProblem { get; }

    /// <summary>The first-run window cannot sign anyone in without an OAuth client: the main window shows the setup message instead.</summary>
    public bool StartupProblemBlocksSignIn => StartupProblem is not null;

    public async ValueTask DisposeAsync()
    {
        Source.Dispose();
        await Services.DisposeAsync().ConfigureAwait(false);
        Services.Store.Dispose();
    }
}

/// <summary>The services behind the reader pane and the composer.</summary>
public sealed record LiveReaderServices(
    LiveConversationProvider Conversations,
    LiveComposerBackend Backend,
    LiveContacts Contacts,
    LiveAiCompose Ai,
    FileTrustedSenderStore TrustedSenders);

/// <summary>Posts to whatever centre it is pointed at; nothing before that.</summary>
public sealed class ForwardingNotificationCenter : INotificationCenter
{
    private volatile INotificationCenter _target = new NoNotifications();

    public void PointAt(INotificationCenter target) => _target = target ?? throw new ArgumentNullException(nameof(target));

    public Task<bool> PrepareAsync() => _target.PrepareAsync();

    public Task PostAsync(MailNotification notification) => _target.PostAsync(notification);

    public Task RemoveAsync(IReadOnlyList<string> ids) => _target.RemoveAsync(ids);
}

internal sealed class AccountColorsAdapter(AccountColorStore store) : IAccountColors
{
    public void Assign(AccountId account) => _ = store.EnsureTint(account);

    public void Remove(AccountId account) => store.RemoveTint(account);
}

/// <summary>The production setup: opens the store, builds the services and loads the first snapshot (AppServicesConfiguration.live).</summary>
public static class LiveServices
{
    public const string PushTopicVariable = "GNATIVE_PUSH_TOPIC";

    /// <summary>The Pub/Sub topic of <c>users.watch</c>, the same as the Mac's <c>GNPushTopic</c> in project.yml. Not a secret.</summary>
    public const string DefaultPushTopic = "projects/gnative/topics/gmail-push";

    /// <summary>The topic to watch: the default; <c>GNATIVE_PUSH_TOPIC</c> overrides it; set but empty turns push off (null).</summary>
    public static string? ResolvePushTopic(IReadOnlyDictionary<string, string>? environment)
    {
        var value = environment is null ? System.Environment.GetEnvironmentVariable(PushTopicVariable) : environment.GetValueOrDefault(PushTopicVariable);
        return value is null ? DefaultPushTopic : value.Trim() is { Length: > 0 } topic ? topic : null;
    }

    public const string SetupMessage =
        "gnative needs a Google OAuth client to sign in. Put your client in %USERPROFILE%\\.config\\gnative\\oauth-client.json "
        + "(or set GNATIVE_OAUTH_CLIENT_ID), then restart gnative.";

    public static async Task<LiveApp> CreateAsync(LiveOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        _ = Directory.CreateDirectory(options.Data.Root);
        var store = MailStore.Open(options.Data.Database, options.Data.Blobs);
        var backend = new JsonFilePreferencesBackend(options.Data.Preferences);
        var preferences = new PreferencesStore(backend);
        var colors = new AccountColorStore(backend);
        var views = new AccountViewStore(options.Data.Views);
        var domain = new DomainPreferences(preferences, backend, views);
        var notifications = new ForwardingNotificationCenter();
        notifications.PointAt(options.NotificationCenter);
        var http = GmailClient.CreateHttpClient();
        var links = new SignInLinks();

        string? problem = null;
        OAuthClient client;
        try
        {
            client = OAuthClient.Load(options.Environment, options.OAuthClientFile);
        }
        catch (AuthException error) when (error.Kind == AuthErrorKind.ClientNotConfigured)
        {
            problem = SetupMessage;
            client = new OAuthClient("not-configured");
        }

        var configured = problem is null;
        var google = new GoogleSignIn(client, http);
        var avatarResolver = BuildAvatarResolver(options, preferences);
        var avatars = new AvatarResolverIngest(avatarResolver);
        var syncConfig = options.SyncConfig ?? new SyncConfig { WatchTopic = ResolvePushTopic(options.Environment) };
        SystemEventSource? system = null;
        if (options.MonitorSystem)
        {
            system = new SystemEventSource();
            system.AttachNetworkMonitoring();
        }

        var configuration = new AppServicesConfiguration
        {
            Store = store,
            TokenStore = options.TokenStore,
            OAuthClient = client,
            Preferences = domain,
            Http = http,
            Colors = new AccountColorsAdapter(colors),
            NotificationCenter = notifications,
            CopyText = options.CopyText,
            Badge = options.Badge,
            SyncConfig = syncConfig,
            Time = options.Time,
            PushTransport = options.PushTransport ?? new ClientWebSocketTransport(),
            DeviceId = DeviceIdFile.Read(options.Data.DeviceId),
            SystemEvents = system,
            Avatars = avatars,
            SignInLinks = links,
            SignIn = (hint, token) => configured
                ? google.SignInAsync(
                    address =>
                    {
                        links.Record(address);
                        return options.OpenBrowser(address);
                    },
                    loginHint: hint,
                    cancellationToken: token)
                : throw AuthException.ClientNotConfigured("no OAuth client"),
        };
        var services = new AppServices(configuration);
        await services.StartAsync(cancellationToken).ConfigureAwait(false);
        var source = await LiveMailSource.CreateAsync(services, options.PostToUi, options.Time).ConfigureAwait(false);

        var keys = new ProtectedFileApiKeyStore(options.Data.AiKeys, options.Protector);
        var agents = new AgentSearch();
        var settings = new SettingsServices(
            new LiveSettingsLibrary(store),
            new LiveAccountAdmin(services),
            new LiveAiSettings(keys, agents, http, new ModelCatalog(http)),
            new NoSystemSettings());
        var reader = new LiveReaderServices(
            new LiveConversationProvider(services, avatarResolver),
            new LiveComposerBackend(services),
            new LiveContacts(services),
            new LiveAiCompose(preferences, keys, agents, http),
            new FileTrustedSenderStore(options.Data.TrustedSenders));
        return new LiveApp(services, source, preferences, colors, views, settings, notifications, problem, reader);
    }

    private static AvatarResolver BuildAvatarResolver(LiveOptions options, PreferencesStore preferences)
    {
        _ = Directory.CreateDirectory(options.Data.Avatars);
        var resolver = new AvatarResolver(options.Data.Avatars, SystemDns.FromSystem(), new HttpClientFetcher(HttpClientFetcher.CreateClient()));
        resolver.ShowSenderLogos = options.ShowSenderLogos && preferences.App.Reading.ShowSenderLogos;

        // Settings, Reading, "Show sender logos" takes effect without a restart.
        preferences.Changed += _ => resolver.ShowSenderLogos = options.ShowSenderLogos && preferences.App.Reading.ShowSenderLogos;
        return resolver;
    }
}

/// <summary>The device id the push relay tells this install by: random, written once, kept.</summary>
public static class DeviceIdFile
{
    public static string Read(string path)
    {
        try
        {
            if (File.Exists(path) && File.ReadAllText(path).Trim() is { Length: > 0 } existing)
            {
                return existing;
            }
        }
        catch (IOException)
        {
            // An unreadable file gets a new id below.
        }

        var id = Guid.NewGuid().ToString("D");
        try
        {
            _ = Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, id);
        }
        catch (IOException)
        {
            // Without a file the id lasts for this run; the relay treats the next run as another device.
        }

        return id;
    }
}

/// <summary>Settings' Windows hooks when no real ones are given (tests).</summary>
internal sealed class NoSystemSettings : ISystemSettings
{
    public DefaultMailReader CurrentMailReader() => new("Unknown", false);

    public void OpenDefaultApps()
    {
    }

    public void OpenNotificationSettings()
    {
    }

    public void PlayNewMailSound()
    {
    }
}
