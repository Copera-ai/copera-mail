using GNative.Core.Auth;
using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Core.Preferences;
using GNative.Core.Store;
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

/// <summary>The live services over the in-memory store and the fake Gmail server: nothing leaves the process.</summary>
internal sealed class ServiceRig : IAsyncDisposable
{
    private ServiceRig(AppServices services, MailStore store, FakeGmail gmail, Account account, InMemoryTokenStore tokens, RecordingCenter center, PreferencesStore preferences)
    {
        Services = services;
        Store = store;
        Gmail = gmail;
        Account = account;
        Tokens = tokens;
        Center = center;
        Preferences = preferences;
    }

    public AppServices Services { get; }

    public MailStore Store { get; }

    public FakeGmail Gmail { get; }

    public Account Account { get; }

    public InMemoryTokenStore Tokens { get; }

    public RecordingCenter Center { get; }

    public PreferencesStore Preferences { get; }

    public AccountId Id => Account.Id;

    public static async Task<ServiceRig> CreateAsync(
        bool withCredential = true,
        int threads = 3,
        string email = "alice@example.test",
        Func<CancellationToken, Task<SignInResult>>? signIn = null,
        TimeProvider? time = null,
        TimeSpan? staleAfter = null)
    {
        var store = MailStore.InMemory();
        var account = new Account(email, "Alice Test");
        await store.SaveAccountAsync(account);
        var gmail = new FakeGmail(email);
        for (var index = 0; index < threads; index++)
        {
            gmail.AddMessage($"t{index}", subject: $"Subject {index}", ageSeconds: index * 60);
        }

        var tokens = new InMemoryTokenStore();
        if (withCredential)
        {
            tokens.Save(AccountKey.Normalize(email), new StoredCredential("refresh-token-for-tests", ["scope"]));
        }

        var backend = new MemoryPreferencesBackend();
        var preferences = new PreferencesStore(backend);
        var center = new RecordingCenter();
        var configuration = new AppServicesConfiguration
        {
            Store = store,
            TokenStore = tokens,
            OAuthClient = new OAuthClient("test-client"),
            Preferences = new DomainPreferences(preferences, backend, new AccountViewStore()),
            SignIn = (_, token) => signIn is null ? Task.FromException<SignInResult>(new InvalidOperationException("no sign-in in tests")) : signIn(token),
            MakeClient = (_, _, _) => SyncEnv.MakeClient(gmail),
            NotificationCenter = center,
            Clock = new ManualClock().Clock,
            Time = time ?? TimeProvider.System,
            SyncStaleAfter = staleAfter ?? TimeSpan.FromSeconds(180),
        };
        var services = new AppServices(configuration);
        await services.StartAsync();
        return new ServiceRig(services, store, gmail, account, tokens, center, preferences);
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
