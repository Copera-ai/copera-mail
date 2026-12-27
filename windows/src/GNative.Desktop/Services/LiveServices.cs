using GNative.Core.AI;
using GNative.Core.Accounts;
using GNative.Core.Avatar;
using GNative.Core.Mail;
using GNative.Core.Preferences;
using GNative.Core.Model;
using GNative.Core.Store;
using GNative.Core.Sync;
using GNative.Desktop.Diagnostics;
using GNative.Desktop.Settings;
using GNative.Desktop.Shell;
using GNative.Desktop.Views;

namespace GNative.Desktop.Services;

/// <summary>
/// Where each file of the app lives under <c>%LOCALAPPDATA%\Copera Mail Data\</c> (never <c>%LOCALAPPDATA%\copera-mail</c>, which is the install
/// folder the updater empties).
/// </summary>
public sealed record DataLocations(string Root)
{
    public string Database => Path.Combine(Root, "mail.sqlite");

    public string Blobs => Path.Combine(Root, "blobs");

    public string Avatars => Path.Combine(Root, "avatars");

    public string TrustedSenders => Path.Combine(Root, "trusted-senders.json");

    public string Preferences => Path.Combine(Root, "preferences.json");

    public string AiKeys => Path.Combine(Root, "ai-keys");

    public string Views => Path.Combine(Root, "views.json");

    /// <summary>The DPAPI files of the app passwords (see <c>FileAppPasswordStore</c>).</summary>
    public string Credentials => Path.Combine(Root, "credentials");

    public static DataLocations ForCurrentUser() => new(AppPaths.ForCurrentUser().DataRoot);
}

/// <summary>The Windows-only pieces and the environment of a live app. Tests pass fakes; the app passes the real ones.</summary>
public sealed class LiveOptions
{
    public required DataLocations Data { get; init; }

    /// <summary>Where the app passwords live (DPAPI files in the app).</summary>
    public required IAppPasswordStore Credentials { get; init; }

    public required IBlobProtector Protector { get; init; }

    /// <summary>Runs an action on the UI thread.</summary>
    public required Action<Action> PostToUi { get; init; }

    public INotificationCenter NotificationCenter { get; init; } = new NoNotifications();

    public IBadgeSink Badge { get; init; } = new NoBadge();

    public Action<string> CopyText { get; init; } = static _ => { };

    public bool MonitorSystem { get; init; } = true;

    public TimeProvider Time { get; init; } = TimeProvider.System;

    public SyncConfig? SyncConfig { get; init; }

    /// <summary>Builds the IMAP and SMTP sides of an account (null: the live ones, Gmail over MailKit). Tests pass fakes.</summary>
    public Func<Account, string, SyncConfig, IAvatarIngest?, AccountServices>? MakeServices { get; init; }

    /// <summary>The connector of "Add account" (null: the live one, IMAP and SMTP logins against Gmail). Tests pass fakes.</summary>
    public Func<LiveAccountConnector.Persist, IAccountConnector>? MakeConnector { get; init; }

    public bool ShowSenderLogos { get; init; } = true;
}

/// <summary>Everything the live window needs, built once.</summary>
public sealed class LiveApp : IAsyncDisposable
{
    private readonly HttpClient _http;

    internal LiveApp(
        AppServices services,
        LiveMailSource source,
        PreferencesStore preferences,
        AccountColorStore colors,
        AccountViewStore views,
        SettingsServices settings,
        ForwardingNotificationCenter notifications,
        HttpClient http,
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
        _http = http;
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

    public async ValueTask DisposeAsync()
    {
        Source.Dispose();
        await Services.DisposeAsync().ConfigureAwait(false);
        Services.Store.Dispose();
        _http.Dispose();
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

    public void Retain(IReadOnlyCollection<AccountId> accounts) => store.Retain(accounts);
}

/// <summary>The production setup: opens the store, builds the services and loads the first snapshot (AppServicesConfiguration.live).</summary>
public static class LiveServices
{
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
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(120) };

        var avatarResolver = BuildAvatarResolver(options, preferences);
        var avatars = new AvatarResolverIngest(avatarResolver);
        var syncConfig = options.SyncConfig ?? new SyncConfig();
        SystemEventSource? system = null;
        if (options.MonitorSystem)
        {
            system = new SystemEventSource();
            system.AttachNetworkMonitoring();
        }

        var configuration = new AppServicesConfiguration
        {
            Store = store,
            Credentials = options.Credentials,
            Preferences = domain,
            Colors = new AccountColorsAdapter(colors),
            NotificationCenter = notifications,
            CopyText = options.CopyText,
            Badge = options.Badge,
            SyncConfig = syncConfig,
            Time = options.Time,
            SystemEvents = system,
            Avatars = avatars,
            MakeServices = options.MakeServices ?? AppServicesConfiguration.CreateLiveServices,
            MakeConnector = options.MakeConnector ?? (static persist => new LiveAccountConnector(persist)),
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
        return new LiveApp(services, source, preferences, colors, views, settings, notifications, http, reader);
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
