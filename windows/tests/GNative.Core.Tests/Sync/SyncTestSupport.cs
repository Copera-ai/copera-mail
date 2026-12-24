using GNative.Core.Gmail;
using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Core.Store;
using GNative.Core.Sync;

namespace GNative.Core.Tests.Sync;

internal sealed class SyncTokens : IAccessTokenProvider
{
    public Task<string> GetAccessTokenAsync(CancellationToken cancellationToken) => Task.FromResult("token");

    public void InvalidateAccessToken()
    {
    }
}

/// <summary>A clock the test moves by hand. <c>SleepAsync</c> waits for real, briefly, so loops under test do not spin.</summary>
internal sealed class ManualClock
{
    private readonly object _gate = new();
    private DateTimeOffset _current;
    private readonly List<TimeSpan> _requested = [];

    public ManualClock(DateTimeOffset? start = null)
    {
        _current = start ?? DateTimeOffset.FromUnixTimeSeconds(1_700_000_000);
        Clock = new SyncClock(
            () => Now,
            async (seconds, token) =>
            {
                lock (_gate)
                {
                    _requested.Add(seconds);
                }

                await Task.Delay(TimeSpan.FromMilliseconds(20), token);
            });
    }

    public SyncClock Clock { get; }

    /// <summary>The durations the engine asked to sleep, in order (the wait really lasts 20 ms).</summary>
    public IReadOnlyList<TimeSpan> Sleeps
    {
        get
        {
            lock (_gate)
            {
                return [.. _requested];
            }
        }
    }

    public DateTimeOffset Now
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    public void Advance(double seconds)
    {
        lock (_gate)
        {
            _current = _current.AddSeconds(seconds);
        }
    }
}

/// <summary>Records every event an account emits.</summary>
internal sealed class EventLog
{
    private readonly object _gate = new();
    private readonly List<SyncEvent> _storage = [];

    public EventLog(System.Threading.Channels.ChannelReader<SyncEvent> reader) =>
        _ = Task.Run(async () =>
        {
            await foreach (var syncEvent in reader.ReadAllAsync())
            {
                lock (_gate)
                {
                    _storage.Add(syncEvent);
                }
            }
        });

    private int Count
    {
        get
        {
            lock (_gate)
            {
                return _storage.Count;
            }
        }
    }

    private List<SyncEvent> Snapshot()
    {
        lock (_gate)
        {
            return [.. _storage];
        }
    }

    /// <summary>What arrived so far, after letting events still in flight land (the channel is read by another task).</summary>
    public async Task<IReadOnlyList<SyncEvent>> EventsAsync()
    {
        var last = -1;
        while (last != Count)
        {
            last = Count;
            await Task.Delay(15);
        }

        return Snapshot();
    }

    public async Task<bool> WaitAsync(Func<IReadOnlyList<SyncEvent>, bool> predicate, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(10));
        while (DateTime.UtcNow < deadline)
        {
            if (predicate(Snapshot()))
            {
                return true;
            }

            await Task.Delay(5);
        }

        return predicate(Snapshot());
    }

    public async Task<IReadOnlyList<AccountSyncStatus>> StatusesAsync() =>
        [.. (await EventsAsync()).Select(e => e.Kind).OfType<SyncEventKind.Status>().Select(status => status.Value)];

    public async Task<IReadOnlyList<SendUpdate>> SendsAsync() =>
        [.. (await EventsAsync()).Select(e => e.Kind).OfType<SyncEventKind.Send>().Select(send => send.Update)];

    public async Task<IReadOnlyList<NewMessage>> NewMessagesAsync() =>
        [.. (await EventsAsync()).Select(e => e.Kind).OfType<SyncEventKind.NewMessages>().SelectMany(list => list.Messages)];

    public async Task<HashSet<string>> ChangedThreadsAsync() =>
        (await EventsAsync()).Select(e => e.Kind).OfType<SyncEventKind.ThreadsChanged>().SelectMany(changed => changed.ThreadIds).ToHashSet();

    public async Task<HashSet<AccountId>> AccountIdsAsync() => (await EventsAsync()).Select(e => e.AccountId).ToHashSet();

    public static bool IsIdle(SyncEvent syncEvent) => syncEvent.Kind is SyncEventKind.Status { Value: AccountSyncStatus.Idle };

    public static bool HasKind<T>(IEnumerable<SyncEvent> events) => events.Any(e => e.Kind is T);

    public static bool Has(IEnumerable<SyncEvent> events, SyncEventKind kind) => events.Any(e => e.Kind == kind);
}

/// <summary>One fictitious account against a fake Gmail, a throwaway store and a hand-moved clock.</summary>
internal sealed class SyncEnv : IAsyncDisposable
{
    private readonly bool _ownsStore;

    private SyncEnv(MailStore store, bool ownsStore, Account account, FakeGmail gmail, ManualClock clock, AccountSync sync, EventLog log)
    {
        Store = store;
        _ownsStore = ownsStore;
        Account = account;
        Gmail = gmail;
        Clock = clock;
        Sync = sync;
        Log = log;
    }

    public MailStore Store { get; }

    public Account Account { get; }

    public FakeGmail Gmail { get; }

    public ManualClock Clock { get; }

    public AccountSync Sync { get; }

    public EventLog Log { get; }

    public AccountId Id => Account.Id;

    public static async Task<SyncEnv> CreateAsync(
        string id = "acc-a",
        string email = "alice@example.test",
        MailStore? store = null,
        Func<SyncConfig, SyncConfig>? configure = null)
    {
        var owned = store is null;
        store ??= MailStore.InMemory();
        var account = new Account(new AccountId(id), email, "Alice Test");
        await store.SaveAccountAsync(account);
        var gmail = new FakeGmail(email);
        var clock = new ManualClock();
        var config = configure?.Invoke(new SyncConfig()) ?? new SyncConfig();
        var client = MakeClient(gmail);
        var sync = new AccountSync(account.Id, client, store, config, clock.Clock);
        return new SyncEnv(store, owned, account, gmail, clock, sync, new EventLog(sync.Events));
    }

    public static GmailClient MakeClient(FakeGmail gmail) =>
        new(new SyncTokens(), new HttpClient(gmail) { Timeout = Timeout.InfiniteTimeSpan }, governor: QuotaGovernor.Unlimited(), retry: RetryPolicy.None);

    public async Task<IReadOnlyList<MailThread>> InboxAsync(int limit = 500) =>
        (await Store.GetThreadsAsync(StoreMailbox.ForLabel(Id, "INBOX"), limit)).Threads;

    public async Task<HashSet<string>> LabelsOfAsync(string messageId) =>
        [.. (await Store.GetMessageAsync(Id, messageId))?.LabelIds ?? []];

    /// <summary>Seeds <paramref name="count"/> Inbox threads, newest first by index.</summary>
    public List<string> Seed(int count, string prefix = "t")
    {
        var threads = new List<string>();
        for (var index = 0; index < count; index++)
        {
            var thread = $"{prefix}{index}";
            Gmail.AddMessage(thread, $"m-{thread}", ageSeconds: index * 10L);
            threads.Add(thread);
        }

        return threads;
    }

    public int RequestCount(string pathSuffix) => Gmail.Requests.Count(request => request.Path.EndsWith(pathSuffix, StringComparison.Ordinal));

    public async ValueTask DisposeAsync()
    {
        await Sync.StopAsync();
        if (_ownsStore)
        {
            Store.Dispose();
        }
    }
}
