using GNative.Core.Model;
using GNative.Core.Sync;

namespace GNative.Core.Tests.Sync;

/// <summary>Ports ActionTests.swift: ActionTests.</summary>
public sealed class ActionTests
{
    private static async Task<SyncEnv> SyncedAsync(int count = 3)
    {
        var env = await SyncEnv.CreateAsync();
        env.Seed(count);
        await env.Sync.SyncNowAsync();
        return env;
    }

    [Fact]
    public async Task An_action_changes_the_store_at_once_and_reaches_gmail_in_one_batch()
    {
        await using var env = await SyncedAsync();
        var operation = (await env.Sync.ArchiveAsync(["t0", "t1"]))!;

        // Optimistic: the rows changed before any request left.
        Assert.DoesNotContain("INBOX", await env.LabelsOfAsync("m-t0"));
        Assert.Empty(env.Gmail.With(s => s.BatchModifies));
        Assert.Equal([operation.Id], (await env.Store.GetPendingOperationsAsync(env.Id)).Select(pending => pending.Id));
        env.Clock.Advance(5);
        await env.Sync.SyncNowAsync();
        var batches = env.Gmail.With(s => s.BatchModifies.ToList());
        Assert.Single(batches);
        Assert.True(batches[0].Contains("m-t0", StringComparison.Ordinal) && batches[0].Contains("m-t1", StringComparison.Ordinal) && batches[0].Contains("INBOX", StringComparison.Ordinal));
        Assert.False(env.Gmail.With(s => s.Messages["m-t0"].Labels.Contains("INBOX")));
        Assert.Equal(OperationStatus.Applied, (await env.Store.GetOperationAsync(operation.Id))!.Status);
    }

    [Fact]
    public async Task Actions_inside_the_delay_wait_for_it()
    {
        await using var env = await SyncedAsync();
        await env.Sync.ArchiveAsync(["t0"]);
        await env.Sync.SyncNowAsync();
        Assert.Empty(env.Gmail.With(s => s.BatchModifies));
    }

    [Fact]
    public async Task A_definitive_failure_reverts_and_emits_the_error_with_the_account()
    {
        await using var env = await SyncedAsync();
        var operation = (await env.Sync.TrashAsync(["t0"]))!;
        env.Gmail.FailNext("/messages/batchModify", 400);
        env.Clock.Advance(5);
        await env.Sync.SyncNowAsync();
        var labels = await env.LabelsOfAsync("m-t0");
        Assert.Contains("INBOX", labels);
        Assert.DoesNotContain("TRASH", labels);
        Assert.Equal(OperationStatus.Reverted, (await env.Store.GetOperationAsync(operation.Id))!.Status);
        Assert.True(await env.Log.WaitAsync(events => events.Any(e => e.Kind is SyncEventKind.ActionFailed failed && failed.OperationId == operation.Id && failed.Kind == OperationKind.Trash)));
        var failure = (await env.Log.EventsAsync()).First(e => e.Kind is SyncEventKind.ActionFailed);
        Assert.Equal(env.Id, failure.AccountId);
    }

    [Fact]
    public async Task A_transient_failure_keeps_the_action_queued_and_retries_it()
    {
        await using var env = await SyncedAsync();
        var operation = (await env.Sync.MarkReadAsync(["t0"]))!;
        env.Gmail.FailNext("/messages/batchModify", 503);
        env.Clock.Advance(5);
        await env.Sync.SyncNowAsync();
        Assert.Equal(OperationStatus.Pending, (await env.Store.GetOperationAsync(operation.Id))!.Status);
        Assert.DoesNotContain("UNREAD", await env.LabelsOfAsync("m-t0"));
        await env.Sync.SyncNowAsync();
        Assert.Equal(OperationStatus.Applied, (await env.Store.GetOperationAsync(operation.Id))!.Status);
    }

    [Fact]
    public async Task Offline_actions_wait_and_go_out_on_reconnect()
    {
        await using var env = await SyncedAsync();
        await env.Sync.StarAsync(["t1"]);
        env.Clock.Advance(5);
        env.Gmail.With(s => s.Offline = true);
        await env.Sync.SyncNowAsync();
        Assert.Single(await env.Store.GetPendingOperationsAsync(env.Id));
        Assert.Contains(new AccountSyncStatus.Offline(env.Clock.Now.AddSeconds(-5)), await env.Log.StatusesAsync());
        env.Gmail.With(s => s.Offline = false);
        await env.Sync.SyncNowAsync();
        Assert.Empty(await env.Store.GetPendingOperationsAsync(env.Id));
        Assert.True(env.Gmail.With(s => s.Messages["m-t1"].Labels.Contains("STARRED")));
    }

    [Fact]
    public async Task Undo_before_the_upload_never_touches_the_network()
    {
        await using var env = await SyncedAsync();
        var operation = (await env.Sync.ArchiveAsync(["t0"]))!;
        await env.Sync.UndoAsync(operation.Id);
        Assert.Contains("INBOX", await env.LabelsOfAsync("m-t0"));
        env.Clock.Advance(5);
        await env.Sync.SyncNowAsync();
        Assert.Empty(env.Gmail.With(s => s.BatchModifies));
    }

    [Fact]
    public async Task Undo_after_the_upload_sends_the_inverse()
    {
        await using var env = await SyncedAsync();
        await env.Sync.ArchiveAsync(["t0"]);
        env.Clock.Advance(5);
        await env.Sync.SyncNowAsync();
        var inverse = (await env.Sync.UndoLastAsync())!;
        Assert.NotNull(inverse.InverseOf);
        Assert.Contains("INBOX", await env.LabelsOfAsync("m-t0"));
        env.Clock.Advance(5);
        await env.Sync.SyncNowAsync();
        Assert.Equal(2, env.Gmail.With(s => s.BatchModifies.Count));
        Assert.True(env.Gmail.With(s => s.Messages["m-t0"].Labels.Contains("INBOX")));
    }

    [Fact]
    public async Task A_stale_remote_state_does_not_overwrite_a_queued_action()
    {
        await using var env = await SyncedAsync();
        await env.Sync.ArchiveAsync(["t0"]);

        // Gmail reports activity on the same thread before the upload: the refetch must keep the queued archive.
        env.Gmail.AddMessage("t0", "m-t0-reply", labels: ["INBOX", "UNREAD"]);
        await env.Sync.SyncNowAsync();
        Assert.DoesNotContain("INBOX", await env.LabelsOfAsync("m-t0"));
        Assert.Contains("INBOX", await env.LabelsOfAsync("m-t0-reply"));
    }

    [Fact]
    public async Task A_login_problem_keeps_the_actions_and_says_so()
    {
        await using var env = await SyncedAsync();
        var operation = (await env.Sync.ArchiveAsync(["t0"]))!;
        env.Gmail.FailNext("/messages/batchModify", 401, count: 5);
        env.Clock.Advance(5);
        await env.Sync.SyncNowAsync();
        Assert.Equal(OperationStatus.Pending, (await env.Store.GetOperationAsync(operation.Id))!.Status);
        Assert.Contains(new AccountSyncStatus.LoginExpired(), await env.Log.StatusesAsync());
        Assert.DoesNotContain("INBOX", await env.LabelsOfAsync("m-t0"));
    }

    [Fact]
    public async Task Moving_a_thread_swaps_the_labels()
    {
        await using var env = await SyncedAsync();
        await env.Sync.MoveAsync(["t2"], "Label_1");
        var labels = await env.LabelsOfAsync("m-t2");
        Assert.True(labels.Contains("Label_1") && !labels.Contains("INBOX"));
    }
}

/// <summary>Ports ActionTests.swift: SnoozeTests.</summary>
public sealed class SnoozeTests
{
    private static async Task<SyncEnv> SyncedAsync()
    {
        var env = await SyncEnv.CreateAsync();
        env.Seed(3);
        await env.Sync.SyncNowAsync();
        return env;
    }

    [Fact]
    public async Task Snoozing_archives_now_and_brings_the_thread_back_unread_at_the_time()
    {
        await using var env = await SyncedAsync();
        var until = env.Clock.Now.AddSeconds(3_600);
        await env.Sync.SnoozeAsync(["t0"], until);
        Assert.DoesNotContain("INBOX", await env.LabelsOfAsync("m-t0"));
        Assert.Equal(until, (await env.Store.GetSnoozeAsync(env.Id, "t0"))!.Until);
        env.Clock.Advance(1_800);
        await env.Sync.SyncNowAsync();
        Assert.DoesNotContain("INBOX", await env.LabelsOfAsync("m-t0"));
        env.Clock.Advance(1_801);
        await env.Sync.SyncNowAsync();
        var labels = await env.LabelsOfAsync("m-t0");
        Assert.True(labels.Contains("INBOX") && labels.Contains("UNREAD"));
        Assert.Null(await env.Store.GetSnoozeAsync(env.Id, "t0"));
        Assert.True(await env.Log.WaitAsync(events => EventLog.Has(events, new SyncEventKind.SnoozeWoke(["t0"]))));

        // Gmail ends up in step: archived at the start, back in the Inbox after the wake.
        env.Clock.Advance(5);
        await env.Sync.SyncNowAsync();
        Assert.True(env.Gmail.With(s => s.Messages["m-t0"].Labels.Contains("INBOX")));
    }

    [Fact]
    public async Task Undo_cancels_the_snooze()
    {
        await using var env = await SyncedAsync();
        var operation = (await env.Sync.SnoozeAsync(["t1"], env.Clock.Now.AddSeconds(600)))!;
        await env.Sync.UndoAsync(operation.Id);
        Assert.Null(await env.Store.GetSnoozeAsync(env.Id, "t1"));
        Assert.Contains("INBOX", await env.LabelsOfAsync("m-t1"));
    }

    [Fact]
    public async Task A_new_message_wakes_the_thread_early()
    {
        await using var env = await SyncedAsync();
        await env.Sync.SnoozeAsync(["t2"], env.Clock.Now.AddSeconds(86_400));
        env.Clock.Advance(5);
        await env.Sync.SyncNowAsync();
        env.Gmail.AddMessage("t2", "m-t2-new");
        await env.Sync.SyncNowAsync();
        Assert.Null(await env.Store.GetSnoozeAsync(env.Id, "t2"));
        Assert.True(await env.Log.WaitAsync(events => EventLog.Has(events, new SyncEventKind.SnoozeWoke(["t2"]))));
    }

    [Fact]
    public async Task A_past_time_is_refused()
    {
        await using var env = await SyncedAsync();
        await Assert.ThrowsAsync<SyncException>(() => env.Sync.SnoozeAsync(["t0"], env.Clock.Now.AddSeconds(-1)));
        await Assert.ThrowsAsync<SyncException>(() => env.Sync.SnoozeAsync([], env.Clock.Now.AddSeconds(60)));
    }

    [Fact]
    public async Task Unsnoozing_returns_the_thread_without_marking_it_unread()
    {
        await using var env = await SyncedAsync();
        await env.Sync.MarkReadAsync(["t0"]);
        await env.Sync.SnoozeAsync(["t0"], env.Clock.Now.AddSeconds(600));
        await env.Sync.UnsnoozeAsync(["t0"]);
        var labels = await env.LabelsOfAsync("m-t0");
        Assert.True(labels.Contains("INBOX") && !labels.Contains("UNREAD"));
        Assert.Null(await env.Store.GetSnoozeAsync(env.Id, "t0"));
    }

    [Fact]
    public async Task A_thread_deleted_on_the_server_loses_its_snooze()
    {
        await using var env = await SyncedAsync();
        await env.Sync.SnoozeAsync(["t1"], env.Clock.Now.AddSeconds(600));
        env.Gmail.DeleteMessage("m-t1");
        env.Clock.Advance(5);
        await env.Sync.SyncNowAsync();
        Assert.Null(await env.Store.GetSnoozeAsync(env.Id, "t1"));
    }
}
