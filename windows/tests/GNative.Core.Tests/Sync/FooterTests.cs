using GNative.Core.Gmail;
using GNative.Core.Model;
using GNative.Core.Store;
using GNative.Core.Sync;

namespace GNative.Core.Tests.Sync;

/// <summary>Ports IdleCycleTests.swift.</summary>
public sealed class IdleCycleTests
{
    private static SyncConfig Quiet(SyncConfig config) => config with { Prefetch = config.Prefetch with { IsEnabled = static () => false }, FlushDelay = TimeSpan.Zero };

    [Fact]
    public async Task After_many_applied_mark_reads_an_idle_account_waits_a_full_interval_and_prunes_the_journal()
    {
        await using var env = await SyncEnv.CreateAsync(configure: Quiet);
        env.Seed(40);
        await env.Sync.SyncNowAsync();
        for (var index = 0; index < 40; index++)
        {
            await env.Sync.MarkReadAsync([$"t{index}"]);
        }

        await env.Sync.SyncNowAsync();
        var applied = await env.Store.GetLatestUndoableOperationAsync(env.Id);
        Assert.Equal(OperationStatus.Applied, applied?.Status);
        Assert.Empty(await env.Store.GetPendingOperationsAsync(env.Id));
        Assert.Equal(TimeSpan.FromSeconds(60), await env.Sync.NextTimeoutAsync());
        env.Clock.Advance(7_200);
        await env.Sync.SyncNowAsync();
        Assert.Null(await env.Store.GetLatestUndoableOperationAsync(env.Id));
    }

    [Fact]
    public async Task A_failure_count_left_by_an_action_that_is_gone_no_longer_speeds_up_the_loop()
    {
        await using var env = await SyncEnv.CreateAsync(configure: Quiet);
        env.Seed(2);
        await env.Sync.SyncNowAsync();
        env.Gmail.FailNext("/messages/batchModify", 500);
        var operation = (await env.Sync.MarkReadAsync(["t0"]))!;
        await env.Sync.SyncNowAsync();
        Assert.Equal(1, env.Sync.FlushFailures);
        await env.Sync.UndoAsync(operation.Id);
        await env.Sync.SyncNowAsync();
        Assert.Equal(TimeSpan.FromSeconds(60), await env.Sync.NextTimeoutAsync());
    }

    [Fact]
    public async Task The_run_loop_sleeps_the_poll_interval_and_publishes_nothing_while_idle()
    {
        await using var env = await SyncEnv.CreateAsync(configure: Quiet);
        env.Seed(3);
        await env.Sync.SyncNowAsync();
        await env.Sync.MarkReadAsync(["t0"]);
        await env.Sync.SyncNowAsync();
        var calls = env.RequestCount("/history");
        env.Sync.Start();
        await Task.Delay(200);
        var settled = (await env.Log.EventsAsync()).Count;
        var settledCalls = env.RequestCount("/history");
        await Task.Delay(300);
        var later = (await env.Log.EventsAsync()).Count;
        var laterCalls = env.RequestCount("/history");
        await env.Sync.StopAsync();
        Assert.True(laterCalls - settledCalls >= 5);
        Assert.True(laterCalls - calls <= 60);
        Assert.True(env.Clock.Sleeps.All(sleep => sleep == TimeSpan.FromSeconds(60)));
        Assert.Equal(settled, later);
    }

    [Fact]
    public async Task A_quiet_cycle_that_finds_new_mail_shows_itself_and_announces_it()
    {
        await using var env = await SyncEnv.CreateAsync(configure: Quiet);
        env.Seed(2);
        await env.Sync.SyncNowAsync();
        env.Sync.Start();
        await Task.Delay(150);
        env.Gmail.AddMessage("fresh", "m-fresh", subject: "Lunch plans", from: "erin@example.test");
        Assert.True(await env.Log.WaitAsync(events => EventLog.HasKind<SyncEventKind.NewMessages>(events)));
        await env.Sync.StopAsync();
        Assert.Contains(new AccountSyncStatus.Syncing(), await env.Log.StatusesAsync());
    }
}

/// <summary>Ports OpenMailboxTests.swift.</summary>
public sealed class OpenMailboxTests
{
    [Fact]
    public async Task Opening_a_label_reads_its_first_page_once_while_a_cycle_is_running_elsewhere()
    {
        await using var env = await SyncEnv.CreateAsync(configure: config => config with { Prefetch = config.Prefetch with { IsEnabled = static () => false } });
        env.Seed(3);
        for (var index = 0; index < 30; index++)
        {
            env.Gmail.AddMessage($"s{index}", $"m-s{index}", labels: ["STARRED"], ageSeconds: index);
        }

        await env.Sync.SyncNowAsync();
        Assert.Empty((await env.Store.GetThreadsAsync(StoreMailbox.ForLabel(env.Id, "STARRED"), 100)).Threads);
        var cycle = env.Sync.SyncNowAsync();
        var page = await env.Sync.OpenMailboxAsync("STARRED");
        await cycle;
        Assert.Equal(30, page?.ThreadIds.Count);
        Assert.Equal(30, (await env.Store.GetThreadsAsync(StoreMailbox.ForLabel(env.Id, "STARRED"), 100)).Threads.Count);
        Assert.Null(await env.Sync.OpenMailboxAsync("STARRED"));
        Assert.Contains("s0", await env.Log.ChangedThreadsAsync());
    }
}

/// <summary>Ports ProgressTests.swift.</summary>
public sealed class ProgressTests
{
    private static bool IsFull(FakeRequest request) => request.Path.Contains("/threads/t", StringComparison.Ordinal);

    [Fact]
    public async Task A_failed_download_emits_the_end_of_its_count()
    {
        await using var env = await SyncEnv.CreateAsync();
        env.Seed(4);
        env.Gmail.FailNext("/threads/t1", 500, 20);
        await Assert.ThrowsAnyAsync<Exception>(() => env.Sync.DownloadAsync(["t0", "t1", "t2", "t3"], false, CancellationToken.None));
        var ends = (await env.Log.EventsAsync()).Select(e => e.Kind).OfType<SyncEventKind.Progress>().Select(progress => progress.Done >= progress.Total).ToList();
        Assert.True(ends[^1]);
    }

    [Fact]
    public async Task Pages_download_as_metadata_and_bodies_come_when_a_conversation_opens()
    {
        await using var env = await SyncEnv.CreateAsync();
        env.Seed(3);
        await env.Sync.SyncNowAsync();
        List<FakeRequest> Gets() => [.. env.Gmail.Requests.Where(IsFull)];
        Assert.Equal(3, Gets().Count);
        Assert.All(Gets(), request => Assert.True(request.Query.Contains("format=metadata", StringComparison.Ordinal) && request.Query.Contains("metadataHeaders=From", StringComparison.Ordinal)));
        Assert.Null(await env.Store.GetBodyAsync(env.Id, "m-t0", BodyFormat.Full));
        Assert.Equal(3, (await env.InboxAsync()).Count);
        await env.Sync.LoadFullThreadAsync("t0");
        var opened = Gets()[^1];
        Assert.True(opened.Path.EndsWith("/threads/t0", StringComparison.Ordinal) && opened.Query.Contains("format=full", StringComparison.Ordinal));
        Assert.NotNull(await env.Store.GetBodyAsync(env.Id, "m-t0", BodyFormat.Full));
        var count = Gets().Count;
        await env.Sync.LoadFullThreadAsync("t0");
        Assert.Equal(count, Gets().Count);
    }

    [Fact]
    public async Task A_thread_with_stored_bodies_is_refetched_in_full_when_it_changes()
    {
        await using var env = await SyncEnv.CreateAsync();
        env.Seed(1);
        await env.Sync.SyncNowAsync();
        await env.Sync.LoadFullThreadAsync("t0");
        await env.Sync.DownloadAsync(["t0"], false, CancellationToken.None);
        var last = env.Gmail.Requests.Last(request => request.Path.EndsWith("/threads/t0", StringComparison.Ordinal));
        Assert.Contains("format=full", last.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_complete_download_emits_the_end_once()
    {
        await using var env = await SyncEnv.CreateAsync();
        env.Seed(3);
        await env.Sync.DownloadAsync(["t0", "t1", "t2"], false, CancellationToken.None);
        var ends = (await env.Log.EventsAsync()).Where(e => e.Kind == new SyncEventKind.Progress(3, 3));
        Assert.Single(ends);
    }
}

/// <summary>Ports StuckFooterTests.swift.</summary>
public sealed class StuckFooterTests
{
    private static SyncConfig Fast(SyncConfig config) => config with
    {
        Prefetch = config.Prefetch with { IsEnabled = static () => false },
        FlushDelay = TimeSpan.Zero,
        CycleStallDeadline = TimeSpan.FromSeconds(0.2),
        OperationDeadline = TimeSpan.FromSeconds(0.2),
        ThreadOpenDeadline = TimeSpan.FromSeconds(0.2),
        PageSize = 2,
    };

    private static async Task WaitForRequestAsync(SyncEnv env, string suffix, int after)
    {
        for (var index = 0; index < 500; index++)
        {
            if (env.RequestCount(suffix) > after)
            {
                return;
            }

            await Task.Delay(10);
        }
    }

    private static bool Quietly(IEnumerable<SyncEvent> events) => events.All(e => e.Kind is not SyncEventKind.Status and not SyncEventKind.Progress);

    [Fact]
    public async Task A_cycle_whose_call_never_answers_is_abandoned_and_the_status_leaves_syncing()
    {
        await using var env = await SyncEnv.CreateAsync(configure: Fast);
        env.Seed(2);
        await env.Sync.SyncNowAsync();
        var seen = env.RequestCount("/history");
        env.Gmail.Hang("/history");
        env.Gmail.AddMessage("t-new", "m-t-new");
        var cycle = Task.Run(() => env.Sync.SyncNowAsync());
        Assert.True(await env.Log.WaitAsync(events => EventLog.Has(events, new SyncEventKind.Status(new AccountSyncStatus.Syncing()))));
        await WaitForRequestAsync(env, "/history", seen);
        env.Clock.Advance(30);
        Assert.False(await cycle);
        var statuses = await env.Log.StatusesAsync();
        var failed = Assert.IsType<AccountSyncStatus.Failed>(statuses[^1]);
        Assert.True(failed.Retryable && failed.Message.Length > 0);
        Assert.False(env.Sync.CycleRunning);
    }

    [Fact]
    public async Task After_an_abandoned_cycle_the_next_one_works()
    {
        await using var env = await SyncEnv.CreateAsync(configure: Fast);
        env.Seed(1);
        await env.Sync.SyncNowAsync();
        var seen = env.RequestCount("/history");
        env.Gmail.Hang("/history");
        var stuck = Task.Run(() => env.Sync.SyncNowAsync());
        await WaitForRequestAsync(env, "/history", seen);
        env.Clock.Advance(30);
        await stuck;
        env.Gmail.With(s => s.Hung = []);
        env.Gmail.AddMessage("later", "m-later");
        Assert.True(await env.Sync.SyncNowAsync());
        Assert.NotNull(await env.Store.GetThreadAsync(env.Id, "later"));
        Assert.IsType<AccountSyncStatus.Idle>((await env.Log.StatusesAsync())[^1]);
    }

    [Fact]
    public async Task A_page_load_that_hangs_fails_at_the_deadline_and_releases_the_foreground()
    {
        await using var env = await SyncEnv.CreateAsync(configure: Fast);
        env.Seed(5);
        await env.Sync.SyncNowAsync();
        var seen = env.RequestCount("/threads");
        env.Gmail.Hang("/threads");
        var load = Task.Run(() => env.Sync.LoadMoreAsync("INBOX"));
        await WaitForRequestAsync(env, "/threads", seen);
        env.Clock.Advance(120);
        var error = await Assert.ThrowsAsync<SyncException>(() => load);
        Assert.Equal(SyncErrorKind.TimedOut, error.Kind);
        Assert.Equal(0, env.Sync.ForegroundBusy);
        var statuses = await env.Log.StatusesAsync();
        Assert.IsType<AccountSyncStatus.Failed>(statuses[^1]);
    }

    [Fact]
    public async Task Opening_a_mailbox_that_hangs_fails_at_the_deadline()
    {
        await using var env = await SyncEnv.CreateAsync(configure: Fast);
        env.Seed(1);
        await env.Sync.SyncNowAsync();
        var seen = env.RequestCount("/threads");
        env.Gmail.Hang("/threads");
        var open = Task.Run(() => env.Sync.OpenMailboxAsync("STARRED"));
        await WaitForRequestAsync(env, "/threads", seen);
        env.Clock.Advance(120);
        var error = await Assert.ThrowsAsync<SyncException>(() => open);
        Assert.Equal(SyncErrorKind.TimedOut, error.Kind);
        Assert.Equal(0, env.Sync.ForegroundBusy);
        Assert.Empty(env.Sync.OpeningMailboxes);
    }

    [Fact]
    public async Task An_old_thread_whose_fetch_hangs_fails_at_the_deadline_and_the_footer_is_untouched()
    {
        await using var env = await SyncEnv.CreateAsync(configure: Fast);
        env.Seed(3);
        await env.Sync.SyncNowAsync();
        var before = (await env.Log.EventsAsync()).Count;
        var seen = env.RequestCount("/threads/t1");
        env.Gmail.Hang("/threads/t1");
        var load = Task.Run(() => env.Sync.LoadFullThreadAsync("t1"));
        await WaitForRequestAsync(env, "/threads/t1", seen);
        env.Clock.Advance(120);
        var error = await Assert.ThrowsAsync<SyncException>(() => load);
        Assert.Equal(SyncErrorKind.TimedOut, error.Kind);
        Assert.Equal(0, env.Sync.ForegroundBusy);
        Assert.True(Quietly((await env.Log.EventsAsync()).Skip(before)));
        Assert.NotNull(await env.Store.GetThreadAsync(env.Id, "t1"));
    }

    [Fact]
    public async Task An_old_thread_whose_fetch_fails_throws_quickly_and_leaves_nothing_on()
    {
        await using var env = await SyncEnv.CreateAsync(configure: Fast);
        env.Seed(3);
        await env.Sync.SyncNowAsync();
        var before = (await env.Log.EventsAsync()).Count;
        env.Gmail.FailNext("/threads/t1", 500, 3);
        await Assert.ThrowsAsync<GmailException>(() => env.Sync.LoadFullThreadAsync("t1"));
        Assert.Equal(0, env.Sync.ForegroundBusy);
        Assert.True(Quietly((await env.Log.EventsAsync()).Skip(before)));
    }

    [Fact]
    public async Task Opening_a_conversation_during_a_quiet_cycle_does_not_make_the_poll_visible()
    {
        await using var env = await SyncEnv.CreateAsync(configure: Fast);
        env.Seed(2);
        await env.Sync.SyncNowAsync();
        var before = (await env.Log.EventsAsync()).Count;
        await env.Sync.LoadFullThreadAsync("t1");
        Assert.True(Quietly((await env.Log.EventsAsync()).Skip(before)));
    }

    [Fact]
    public async Task The_background_prefetch_never_puts_a_status_or_a_count_in_the_footer()
    {
        await using var env = await SyncEnv.CreateAsync(configure: config => config with
        {
            Prefetch = config.Prefetch with { QuietPeriod = TimeSpan.Zero, PollInterval = TimeSpan.FromSeconds(0.01), BatchSize = 3, Concurrency = 1 },
            FlushDelay = TimeSpan.Zero,
        });
        env.Seed(8);
        await env.Sync.SyncNowAsync();
        var before = (await env.Log.EventsAsync()).Count;
        await env.Sync.PrefetchToCompletionAsync();
        var events = (await env.Log.EventsAsync()).Skip(before).ToList();
        Assert.NotEmpty(events);
        Assert.True(Quietly(events));
        Assert.Equal(new AccountSyncStatus.Idle(env.Sync.LastSync), env.Sync.Status);
    }
}

/// <summary>Ports StuckFooterTests.swift: OperationDeadlineTests.</summary>
public sealed class OperationDeadlineTests
{
    private static readonly SyncClock Real = SyncClock.System;

    [Fact]
    public async Task A_finished_operation_returns_its_value() =>
        Assert.Equal(42, await SyncDeadline.RunAsync(Real, TimeSpan.FromSeconds(5), null, _ => Task.FromResult(42), CancellationToken.None));

    [Fact]
    public async Task A_thrown_error_is_passed_on() =>
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SyncDeadline.RunAsync<int>(Real, TimeSpan.FromSeconds(5), null, _ => throw new InvalidOperationException("boom"), CancellationToken.None));

    [Fact]
    public async Task An_operation_that_never_returns_is_given_up_on_even_if_it_ignores_cancellation()
    {
        var started = DateTime.UtcNow;
        var error = await Assert.ThrowsAsync<SyncException>(() =>
            SyncDeadline.RunAsync(Real, TimeSpan.FromSeconds(0.1), null, _ => new TaskCompletionSource<int>().Task, CancellationToken.None));
        Assert.Equal(SyncErrorKind.TimedOut, error.Kind);
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(3));
    }

    [Fact]
    public async Task A_heartbeat_keeps_a_slow_operation_alive()
    {
        var beat = new Heartbeat(Real.Now);
        var value = await SyncDeadline.RunAsync(
            Real,
            TimeSpan.FromSeconds(0.3),
            beat,
            async token =>
            {
                for (var index = 0; index < 8; index++)
                {
                    await Task.Delay(100, token);
                    beat.Beat();
                }

                return 7;
            },
            CancellationToken.None);
        Assert.Equal(7, value);
    }

    [Fact]
    public async Task No_heartbeat_means_it_is_cut_after_the_deadline()
    {
        var beat = new Heartbeat(Real.Now);
        var error = await Assert.ThrowsAsync<SyncException>(() =>
            SyncDeadline.RunAsync(Real, TimeSpan.FromSeconds(0.2), beat, async token => { await Task.Delay(TimeSpan.FromSeconds(30), token); return 1; }, CancellationToken.None));
        Assert.Equal(SyncErrorKind.TimedOut, error.Kind);
    }

    [Fact]
    public async Task Cancelling_the_caller_cancels_the_operation()
    {
        using var cts = new CancellationTokenSource();
        var task = SyncDeadline.RunAsync(Real, TimeSpan.FromSeconds(30), null, async token => { await Task.Delay(TimeSpan.FromSeconds(30), token); return 1; }, cts.Token);
        await Task.Delay(50);
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
    }
}
