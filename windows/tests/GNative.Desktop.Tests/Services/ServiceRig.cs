using GNative.Core.Accounts;
using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Core.Preferences;
using GNative.Core.Store;
using GNative.Core.Sync;
using GNative.Core.Tests.Sync;
using GNative.Desktop.Services;
using GNative.Desktop.Shell;
using GNative.Desktop.Views;

namespace GNative.Desktop.Tests.Services;

internal sealed class RecordingCenter : INotificationCenter
{
    private readonly object _gate = new();
    private readonly List<MailNotification> _posted = [];
    private readonly List<string> _removed = [];

    public IReadOnlyList<MailNotification> Posted
    {
        get
        {
            lock (_gate)
            {
                return [.. _posted];
            }
        }
    }

    public IReadOnlyList<string> Removed
    {
        get
        {
            lock (_gate)
            {
                return [.. _removed];
            }
        }
    }

    public Task<bool> PrepareAsync() => Task.FromResult(true);

    public Task PostAsync(MailNotification notification)
    {
        lock (_gate)
        {
            _posted.Add(notification);
        }

        return Task.CompletedTask;
    }

    public Task RemoveAsync(IReadOnlyList<string> ids)
    {
        lock (_gate)
        {
            _removed.AddRange(ids);
        }

        return Task.CompletedTask;
    }
}

/// <summary>An account connector that never touches the network: verification passes unless <see cref="Failure"/> is set.</summary>
internal sealed class FakeConnector : IAccountConnector
{
    public LiveAccountConnector.Persist? Persist { get; set; }

    public AccountConnectorError? Failure { get; set; }

    public List<string> Verified { get; } = [];

    public Task VerifyAsync(string email, string password, CancellationToken cancellationToken = default)
    {
        Verified.Add(email);
        return Failure is { } error ? Task.FromException(new AccountConnectorException(error)) : Task.CompletedTask;
    }

    public async Task<Account> ConnectAsync(string email, string password, CancellationToken cancellationToken = default)
    {
        await VerifyAsync(email, password, cancellationToken);
        return await Persist!(email, AppPasswordInput.Normalized(password), cancellationToken);
    }
}

/// <summary>The live services over the in-memory store and the fake Gmail server: nothing leaves the process.</summary>
internal sealed class ServiceRig : IAsyncDisposable
{
    private ServiceRig(AppServices services, MailStore store, FakeGmailServer gmail, FakeSubmitter submitter, FakeConnector connector, IReadOnlyList<ulong> messages, Account account, InMemoryAppPasswordStore credentials, RecordingCenter center, PreferencesStore preferences)
    {
        Services = services;
        Store = store;
        Gmail = gmail;
        Submitter = submitter;
        Connector = connector;
        Messages = messages;
        Account = account;
        Credentials = credentials;
        Center = center;
        Preferences = preferences;
    }

    public AppServices Services { get; }

    public MailStore Store { get; }

    public FakeGmailServer Gmail { get; }

    public FakeSubmitter Submitter { get; }

    public FakeConnector Connector { get; }

    /// <summary>The seeded messages, newest first; the thread id of each is <see cref="ThreadOf"/>.</summary>
    public IReadOnlyList<ulong> Messages { get; }

    public Account Account { get; }

    public InMemoryAppPasswordStore Credentials { get; }

    public RecordingCenter Center { get; }

    public PreferencesStore Preferences { get; }

    public AccountId Id => Account.Id;

    /// <summary>The store thread id of the n-th seeded conversation.</summary>
    public string ThreadOf(int index) => FakeGmailServer.Hex(Messages[index]);

    public static async Task<ServiceRig> CreateAsync(
        bool withCredential = true,
        int threads = 3,
        string email = "alice@example.test",
        TimeProvider? time = null,
        TimeSpan? staleAfter = null,
        Func<string, Exception?>? fault = null,
        bool prefetch = true)
    {
        var store = MailStore.InMemory();
        var account = new Account(email, "Alice Test");
        await store.SaveAccountAsync(account);
        var gmail = new FakeGmailServer(email) { Fault = fault };
        var submitter = new FakeSubmitter { OnSent = raw => gmail.SaveSentCopy(raw) };
        var messages = new List<ulong>();
        for (var index = 0; index < threads; index++)
        {
            messages.Add(gmail.Add($"Subject {index}", ageSeconds: index * 60));
        }

        var connector = new FakeConnector();
        var credentials = new InMemoryAppPasswordStore();
        if (withCredential)
        {
            credentials.Save(email, "abcdefghijklmnop");
        }

        var backend = new MemoryPreferencesBackend();
        var preferences = new PreferencesStore(backend);
        var center = new RecordingCenter();
        var configuration = new AppServicesConfiguration
        {
            Store = store,
            Credentials = credentials,
            MakeConnector = persist =>
            {
                connector.Persist = persist;
                return connector;
            },
            Preferences = new DomainPreferences(preferences, backend, new AccountViewStore()),
            MakeServices = (_, _, config, avatars) => new AccountServices(gmail, submitter, config, avatars),
            SyncConfig = new SyncConfig { IdleEnabled = false, BackfillEnabled = false, Prefetch = new PrefetchPolicy { IsEnabled = () => prefetch } },
            NotificationCenter = center,
            Clock = new ManualClock().Clock,
            Time = time ?? TimeProvider.System,
            SyncStaleAfter = staleAfter ?? TimeSpan.FromSeconds(180),
        };
        var services = new AppServices(configuration);
        await services.StartAsync();
        if (withCredential)
        {
            // The first cycle ends before a test injects its own status events: otherwise the real sync's "syncing" can land after them.
            _ = await UntilAsync(async () =>
                await store.GetMailboxSyncStateAsync(account.Id, "[Gmail]/All Mail") is not null
                && services.AggregateStatus().Kind == SyncStatusKind.Synced);
        }

        return new ServiceRig(services, store, gmail, submitter, connector, messages, account, credentials, center, preferences);
    }

    /// <summary>Waits until the condition holds (the sync runs on its own tasks), up to ten seconds.</summary>
    public static async Task<bool> UntilAsync(Func<Task<bool>> condition, int seconds = 10)
    {
        var deadline = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < deadline)
        {
            if (await condition())
            {
                return true;
            }

            await Task.Delay(25);
        }

        return await condition();
    }

    public Task<bool> InboxHasAsync(int count) =>
        UntilAsync(async () => (await Store.GetThreadsAsync(StoreMailbox.ForLabel(Id, SystemLabel.Inbox), 100)).Threads.Count >= count);

    public async ValueTask DisposeAsync()
    {
        await Services.DisposeAsync();
    }
}
