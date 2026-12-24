using GNative.Core.Gmail;
using GNative.Core.Mail;
using GNative.Core.Model;
using GNative.Core.Push;
using GNative.Core.Store;
using GNative.Core.Sync;

namespace GNative.Core.Tests.Sync;

/// <summary>Ports EngineTests.swift: EngineTests.</summary>
public sealed class EngineTests
{
    [Fact]
    public async Task The_background_loop_syncs_on_start_and_on_wake()
    {
        await using var env = await SyncEnv.CreateAsync();
        env.Seed(2);
        env.Sync.Start();
        Assert.True(await env.Log.WaitAsync(events => EventLog.Has(events, new SyncEventKind.Progress(2, 2))));
        env.Gmail.AddMessage("fresh", "m-fresh");
        env.Sync.Wake();
        Assert.True(await env.Log.WaitAsync(events => EventLog.Has(events, new SyncEventKind.ThreadsChanged(["fresh"]))));
        await env.Sync.StopAsync();
    }

    [Fact]
    public async Task The_loop_falls_back_to_polling_without_any_wake()
    {
        await using var env = await SyncEnv.CreateAsync(configure: config => config with { PollInterval = TimeSpan.FromSeconds(0.02) });
        env.Seed(1);
        env.Sync.Start();
        Assert.True(await env.Log.WaitAsync(events => events.Any(EventLog.IsIdle)));
        env.Gmail.AddMessage("polled", "m-polled");

        // The test clock's sleep is 20 ms of real time, so the loop polls on its own.
        Assert.True(await env.Log.WaitAsync(events => EventLog.Has(events, new SyncEventKind.ThreadsChanged(["polled"]))));
        await env.Sync.StopAsync();
    }

    [Fact]
    public async Task Stop_finishes_the_event_stream()
    {
        await using var env = await SyncEnv.CreateAsync();
        env.Sync.Start();
        await env.Sync.StopAsync();
        await foreach (var unused in env.Sync.ReadEventsAsync().WithCancellation(new CancellationTokenSource(TimeSpan.FromSeconds(5)).Token))
        {
            _ = unused;
        }
    }

    [Fact]
    public async Task A_login_failure_is_reported_and_nothing_is_written()
    {
        await using var env = await SyncEnv.CreateAsync();
        env.Gmail.FailNext("/profile", 401, count: 5);
        Assert.False(await env.Sync.SyncNowAsync());
        Assert.True(await env.Log.WaitAsync(events => EventLog.Has(events, new SyncEventKind.Status(new AccountSyncStatus.LoginExpired()))));
        Assert.Null((await env.Store.GetSyncStateAsync(env.Id))?.HistoryId);
    }

    [Fact]
    public async Task Offline_is_reported_with_the_last_sync_time()
    {
        await using var env = await SyncEnv.CreateAsync();
        env.Seed(1);
        await env.Sync.SyncNowAsync();
        var synced = env.Clock.Now;
        env.Clock.Advance(60);
        env.Gmail.With(s => s.Offline = true);
        Assert.False(await env.Sync.SyncNowAsync());
        Assert.True(await env.Log.WaitAsync(events => EventLog.Has(events, new SyncEventKind.Status(new AccountSyncStatus.Offline(synced)))));
        env.Gmail.With(s => s.Offline = false);
        Assert.True(await env.Sync.SyncNowAsync());
        var back = env.Clock.Now;
        Assert.True(await env.Log.WaitAsync(events => events.Count > 0 && events[^1].Kind == new SyncEventKind.Status(new AccountSyncStatus.Idle(back))));
    }

    [Fact]
    public async Task A_server_error_is_an_error_state_the_user_can_retry()
    {
        await using var env = await SyncEnv.CreateAsync();
        env.Gmail.FailNext("/profile", 500, count: 5);
        Assert.False(await env.Sync.SyncNowAsync());
        Assert.True(await env.Log.WaitAsync(events => EventLog.Has(events, new SyncEventKind.Status(new AccountSyncStatus.Failed("users.getProfile: HTTP 500", true)))));
    }

    [Fact]
    public async Task The_watch_is_renewed_daily_and_stopped_when_the_account_goes()
    {
        await using var env = await SyncEnv.CreateAsync(configure: config => config with { WatchTopic = "projects/example/topics/gmail" });
        env.Seed(1);
        await env.Sync.SyncNowAsync();
        Assert.Equal(1, env.Gmail.With(s => s.Watches.Count));
        Assert.Contains("topicName", env.Gmail.With(s => s.Watches[0]), StringComparison.Ordinal);
        env.Clock.Advance(3_600);
        await env.Sync.SyncNowAsync();
        Assert.Equal(1, env.Gmail.With(s => s.Watches.Count));
        env.Clock.Advance(24 * 3_600);
        await env.Sync.SyncNowAsync();
        Assert.Equal(2, env.Gmail.With(s => s.Watches.Count));
        await env.Sync.StopAsync(stopWatch: true);
        Assert.Equal(1, env.Gmail.With(s => s.Stops));
    }

    [Fact]
    public async Task Without_a_topic_no_watch_is_created()
    {
        await using var env = await SyncEnv.CreateAsync();
        await env.Sync.SyncNowAsync();
        Assert.Empty(env.Gmail.With(s => s.Watches.ToList()));
    }

    [Fact]
    public async Task A_failing_watch_does_not_fail_the_cycle()
    {
        await using var env = await SyncEnv.CreateAsync(configure: config => config with { WatchTopic = "projects/example/topics/gmail" });
        env.Gmail.FailNext("/watch", 403, count: 3);
        Assert.True(await env.Sync.SyncNowAsync());
    }

    [Fact]
    public async Task Quitting_without_the_stop_flag_never_calls_users_stop()
    {
        await using var env = await SyncEnv.CreateAsync(configure: config => config with { WatchTopic = "projects/example/topics/gmail" });
        env.Seed(1);
        await env.Sync.SyncNowAsync();
        await env.Sync.StopAsync();
        Assert.Equal(0, env.Gmail.With(s => s.Stops));
    }
}

/// <summary>Ports EngineTests.swift: TwoAccountTests.</summary>
public sealed class TwoAccountTests
{
    private sealed record Snapshot(Dictionary<string, List<string>> Threads, List<long> Pending);

    private static async Task<Snapshot> SnapshotAsync(SyncEnv env)
    {
        var threads = new Dictionary<string, List<string>>();
        foreach (var thread in (await env.Store.GetThreadsAsync(StoreMailbox.AllMail(env.Id), 500)).Threads)
        {
            foreach (var id in await env.Store.GetMessageIdsAsync(env.Id, thread.Id))
            {
                threads[$"{thread.Id}/{id}"] = [.. (await env.LabelsOfAsync(id)).Order(StringComparer.Ordinal)];
            }
        }

        return new Snapshot(threads, [.. (await env.Store.GetPendingOperationsAsync(env.Id)).Select(operation => operation.Id)]);
    }

    private static void AssertSame(Snapshot expected, Snapshot actual)
    {
        Assert.Equal(expected.Pending, actual.Pending);
        Assert.Equal(expected.Threads.Keys.Order(StringComparer.Ordinal), actual.Threads.Keys.Order(StringComparer.Ordinal));
        foreach (var (key, labels) in expected.Threads)
        {
            Assert.Equal(labels, actual.Threads[key]);
        }
    }

    [Fact]
    public async Task An_event_of_account_B_only_carries_B_and_never_touches_account_As_rows()
    {
        using var store = MailStore.InMemory();
        await using var a = await SyncEnv.CreateAsync("acc-a", "alice@example.test", store);
        await using var b = await SyncEnv.CreateAsync("acc-b", "bob@example.test", store);

        // The same thread and message ids in both accounts: only the account keeps them apart.
        a.Seed(3);
        b.Seed(4);
        await a.Sync.SyncNowAsync();
        await b.Sync.SyncNowAsync();
        await a.Sync.MarkReadAsync(["t0"]);
        var before = await SnapshotAsync(a);
        var eventsBefore = (await a.Log.EventsAsync()).Count;

        await b.Sync.ArchiveAsync(["t0", "t1"]);
        b.Gmail.AddMessage("b-new", "m-b-new");
        b.Clock.Advance(5);
        await b.Sync.SyncNowAsync();

        AssertSame(before, await SnapshotAsync(a));
        Assert.Equal(eventsBefore, (await a.Log.EventsAsync()).Count);
        Assert.Equal([b.Id], await b.Log.AccountIdsAsync());
        Assert.Equal([a.Id], await a.Log.AccountIdsAsync());
        Assert.NotNull(await b.Store.GetThreadAsync(b.Id, "b-new"));
        Assert.Null(await a.Store.GetThreadAsync(a.Id, "b-new"));
        Assert.DoesNotContain("INBOX", await b.LabelsOfAsync("m-t0"));
        Assert.Contains("INBOX", await a.LabelsOfAsync("m-t0"));
        Assert.Empty(a.Gmail.With(s => s.BatchModifies.ToList()));
    }

    [Fact]
    public async Task Each_account_keeps_its_own_history_id()
    {
        using var store = MailStore.InMemory();
        await using var a = await SyncEnv.CreateAsync("acc-a", "alice@example.test", store);
        await using var b = await SyncEnv.CreateAsync("acc-b", "bob@example.test", store);
        a.Seed(1);
        b.Seed(1);
        b.Gmail.With(s => s.HistoryId = 5_000);
        await a.Sync.SyncNowAsync();
        await b.Sync.SyncNowAsync();
        var first = (await store.GetSyncStateAsync(a.Id))!.HistoryId!.Value;
        var second = (await store.GetSyncStateAsync(b.Id))!.HistoryId!.Value;
        Assert.True(first < 2_000 && second >= 5_000);
    }
}

/// <summary>Ports EngineTests.swift: CoordinatorTests.</summary>
public sealed class CoordinatorTests
{
    /// <summary>A clock whose sleeps last longer than any test: only wakes start cycles.</summary>
    private static SyncClock Quiet { get; } = new(
        () => DateTimeOffset.FromUnixTimeSeconds(1_700_000_000),
        (_, token) => Task.Delay(TimeSpan.FromHours(1), token));

    /// <summary>Waits last 20 ms: the poll loop and the restart timer both run quickly.</summary>
    private static SyncClock Fast { get; } = new(
        () => DateTimeOffset.FromUnixTimeSeconds(1_700_000_000),
        (_, token) => Task.Delay(TimeSpan.FromMilliseconds(20), token));

    private static AccountServices Services(SyncEnv env, string? topic = null, bool token = false)
    {
        PushTokenProvider? provider = token ? (_, _) => Task.FromResult("id-token") : null;
        return new AccountServices(SyncEnv.MakeClient(env.Gmail), provider, new SyncConfig { WatchTopic = topic });
    }

    private static async Task<bool> UntilAsync(Func<bool> condition, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(10));
        while (DateTime.UtcNow < deadline)
        {
            if (condition())
            {
                return true;
            }

            await Task.Delay(10);
        }

        return condition();
    }

    [Fact]
    public async Task Accounts_are_added_synced_and_merged_into_one_stream()
    {
        using var store = MailStore.InMemory();
        await using var a = await SyncEnv.CreateAsync("acc-a", "alice@example.test", store);
        await using var b = await SyncEnv.CreateAsync("acc-b", "bob@example.test", store);
        a.Seed(2);
        b.Seed(3);
        await using var coordinator = new SyncCoordinator(store, "dev", new SyncPushTransport(), clock: Quiet);
        var log = new EventLog(coordinator.Events);
        await coordinator.AddAsync(a.Account, Services(a));
        await coordinator.AddAsync(b.Account, Services(b));
        Assert.True(await log.WaitAsync(events =>
            events.Any(e => e.AccountId == a.Id && e.Kind == new SyncEventKind.Progress(2, 2))
            && events.Any(e => e.AccountId == b.Id && e.Kind == new SyncEventKind.Progress(3, 3))));
        Assert.Equal([a.Id, b.Id], coordinator.AccountIds);
        Assert.Equal(2, (await store.GetThreadsAsync(StoreMailbox.ForLabel(a.Id, "INBOX"), 50)).Threads.Count);
        Assert.Equal(3, (await store.GetThreadsAsync(StoreMailbox.ForLabel(b.Id, "INBOX"), 50)).Threads.Count);
        await coordinator.ShutdownAsync();
    }

    [Fact]
    public async Task The_global_state_follows_the_accounts()
    {
        using var store = MailStore.InMemory();
        await using var a = await SyncEnv.CreateAsync("acc-a", "alice@example.test", store);
        await using var b = await SyncEnv.CreateAsync("acc-b", "bob@example.test", store);
        await using var coordinator = new SyncCoordinator(store, "dev", new SyncPushTransport(), clock: Quiet);
        var log = new EventLog(coordinator.Events);
        await coordinator.AddAsync(a.Account, Services(a));
        await coordinator.AddAsync(b.Account, Services(b));
        Assert.True(await log.WaitAsync(events => events.Count(EventLog.IsIdle) >= 2));
        Assert.Equal(new GlobalSyncState(), coordinator.State);
        a.Gmail.With(s => s.Offline = true);
        coordinator.SyncAll();
        await Task.Delay(100);
        Assert.False(coordinator.State.IsOffline, "one account still online");
        b.Gmail.With(s => s.Offline = true);
        coordinator.SyncAll();
        Assert.True(await UntilAsync(() => coordinator.State.IsOffline));
        await coordinator.ShutdownAsync();
    }

    [Fact]
    public async Task Removing_an_account_stops_it_and_leaves_the_other_running()
    {
        using var store = MailStore.InMemory();
        await using var a = await SyncEnv.CreateAsync("acc-a", "alice@example.test", store);
        await using var b = await SyncEnv.CreateAsync("acc-b", "bob@example.test", store);
        a.Seed(1);
        b.Seed(1);
        await using var coordinator = new SyncCoordinator(store, "dev", new SyncPushTransport(), clock: Quiet);
        var log = new EventLog(coordinator.Events);
        await coordinator.AddAsync(a.Account, Services(a, "projects/example/topics/gmail"));
        await coordinator.AddAsync(b.Account, Services(b));
        Assert.True(await log.WaitAsync(events => events.Where(e => e.Kind == new SyncEventKind.Progress(1, 1)).Select(e => e.AccountId).ToHashSet().SetEquals([a.Id, b.Id])));
        await coordinator.RemoveAsync(a.Id, purge: true);

        // Without stopWatch the mailbox's push is left alone: other devices keep it.
        Assert.Equal(0, a.Gmail.With(s => s.Stops));
        Assert.Null(await store.GetAccountAsync(a.Id));
        Assert.NotNull(await store.GetAccountAsync(b.Id));
        var count = (await log.EventsAsync()).Count;
        a.Gmail.AddMessage("ignored", "m-ignored");
        b.Gmail.AddMessage("seen", "m-seen");
        coordinator.SyncAll();
        Assert.True(await log.WaitAsync(events => events.Any(e => e.AccountId == b.Id && e.Kind == new SyncEventKind.ThreadsChanged(["seen"]))));
        Assert.All((await log.EventsAsync()).Skip(count), e => Assert.Equal(b.Id, e.AccountId));
        Assert.Equal([b.Id], coordinator.AccountIds);
        await coordinator.ShutdownAsync();
    }

    [Fact]
    public async Task Removing_with_stop_watch_calls_users_stop_once_and_shutdown_never()
    {
        using var store = MailStore.InMemory();
        await using var a = await SyncEnv.CreateAsync("acc-a", "alice@example.test", store);
        await using var b = await SyncEnv.CreateAsync("acc-b", "bob@example.test", store);
        a.Seed(1);
        b.Seed(1);
        await using var coordinator = new SyncCoordinator(store, "dev", new SyncPushTransport(), clock: Quiet);
        var log = new EventLog(coordinator.Events);
        await coordinator.AddAsync(a.Account, Services(a, "projects/example/topics/gmail"));
        await coordinator.AddAsync(b.Account, Services(b, "projects/example/topics/gmail"));
        Assert.True(await log.WaitAsync(events => events.Where(e => e.Kind == new SyncEventKind.Progress(1, 1)).Select(e => e.AccountId).ToHashSet().SetEquals([a.Id, b.Id])));
        await coordinator.RemoveAsync(a.Id, stopWatch: true);
        Assert.Equal(1, a.Gmail.With(s => s.Stops));

        // Quitting the app never ends push for the mailbox, even with a watch registered.
        await coordinator.ShutdownAsync();
        Assert.Equal(1, a.Gmail.With(s => s.Stops));
        Assert.Equal(0, b.Gmail.With(s => s.Stops));
    }

    [Fact]
    public async Task Push_ready_recovers_and_changed_triggers_an_incremental_sync()
    {
        using var store = MailStore.InMemory();
        await using var a = await SyncEnv.CreateAsync("acc-a", "alice@example.test", store);
        a.Seed(2);
        var transport = new SyncPushTransport();
        await using var coordinator = new SyncCoordinator(store, "11111111-2222-4333-8444-555555555555", transport, clock: Quiet);
        var log = new EventLog(coordinator.Events);
        await coordinator.AddAsync(a.Account, Services(a, "projects/example/topics/gmail", token: true));
        Assert.True(await log.WaitAsync(events => EventLog.Has(events, new SyncEventKind.Progress(2, 2))));

        // Connected: the account's hash and the stable device id identify the connection.
        Assert.True(await UntilAsync(() => transport.Urls.Count > 0));
        var url = transport.Urls[0].AbsoluteUri;
        Assert.Contains("account=" + PushAccount.Hash("alice@example.test"), url, StringComparison.Ordinal);
        Assert.Contains("device=11111111-2222-4333-8444-555555555555", url, StringComparison.Ordinal);

        // A message arrives while the loop is asleep (a one hour poll): only the push can bring it in.
        a.Gmail.AddMessage("pushed", "m-pushed");
        transport.Connections[0].Feed("{\"type\":\"gmail.changed\",\"historyId\":\"123456\"}");
        Assert.True(await log.WaitAsync(events => EventLog.Has(events, new SyncEventKind.ThreadsChanged(["pushed"]))));
        await coordinator.ShutdownAsync();
    }

    [Fact]
    public async Task A_relay_that_refuses_push_leaves_polling_working()
    {
        using var store = MailStore.InMemory();
        await using var a = await SyncEnv.CreateAsync("acc-a", "alice@example.test", store);
        a.Seed(1);
        var transport = new RefusingPushTransport(int.MaxValue);
        await using var coordinator = new SyncCoordinator(store, "dev", transport, clock: Fast, pushRestartAfter: TimeSpan.FromSeconds(3_600));
        var log = new EventLog(coordinator.Events);
        await coordinator.AddAsync(a.Account, Services(a, "projects/example/topics/gmail", token: true));
        Assert.True(await log.WaitAsync(events => EventLog.Has(events, new SyncEventKind.ThreadsChanged(["t0"]))));
        a.Gmail.AddMessage("polled", "m-polled");
        Assert.True(await log.WaitAsync(events => EventLog.Has(events, new SyncEventKind.ThreadsChanged(["polled"]))));
        Assert.True(transport.Attempts >= 1);
        await coordinator.ShutdownAsync();
    }

    [Fact]
    public async Task A_client_that_stopped_for_good_is_started_again_later()
    {
        using var store = MailStore.InMemory();
        await using var a = await SyncEnv.CreateAsync("acc-a", "alice@example.test", store);
        a.Seed(1);
        var transport = new RefusingPushTransport(1);
        await using var coordinator = new SyncCoordinator(store, "dev", transport, clock: Fast, pushRestartAfter: TimeSpan.FromSeconds(0.05));
        await coordinator.AddAsync(a.Account, Services(a, "projects/example/topics/gmail", token: true));
        Assert.True(await UntilAsync(() => transport.Accepted > 0));
        Assert.True(transport.Attempts >= 2);
        Assert.Equal(1, transport.Accepted);
        await coordinator.ShutdownAsync();
    }

    [Fact]
    public async Task No_topic_means_no_push_client()
    {
        using var store = MailStore.InMemory();
        await using var a = await SyncEnv.CreateAsync("acc-a", "alice@example.test", store);
        var transport = new RefusingPushTransport(0);
        await using var coordinator = new SyncCoordinator(store, "dev", transport, clock: Quiet);
        await coordinator.AddAsync(a.Account, Services(a, topic: null, token: true));
        await Task.Delay(150);
        Assert.Equal(0, transport.Attempts);
        await coordinator.ShutdownAsync();
    }

    [Fact]
    public async Task A_reconnected_push_runs_a_recovery_sync()
    {
        using var store = MailStore.InMemory();
        await using var a = await SyncEnv.CreateAsync("acc-a", "alice@example.test", store);
        a.Seed(1);
        var transport = new SyncPushTransport();
        await using var coordinator = new SyncCoordinator(store, "dev", transport, clock: Quiet);
        var log = new EventLog(coordinator.Events);
        await coordinator.AddAsync(a.Account, Services(a, "projects/example/topics/gmail", token: true));

        // Two quiet cycles: the first sync and the recovery sync the first `ready` asks for.
        Assert.True(await log.WaitAsync(events => events.Count(EventLog.IsIdle) >= 2));

        // The notice was lost while the socket was down; the next ready must find the message.
        a.Gmail.AddMessage("missed", "m-missed");
        Assert.True(await UntilAsync(() => transport.Connections.Count > 0));
        transport.Connections[0].Drop(1006);
        Assert.True(await log.WaitAsync(events => EventLog.Has(events, new SyncEventKind.ThreadsChanged(["missed"])), TimeSpan.FromSeconds(15)));
        Assert.True(transport.Connections.Count >= 2);
        await coordinator.ShutdownAsync();
    }
}
