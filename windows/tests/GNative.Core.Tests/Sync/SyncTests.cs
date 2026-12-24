using GNative.Core.Model;
using GNative.Core.Store;
using GNative.Core.Sync;

namespace GNative.Core.Tests.Sync;

/// <summary>Ports SyncTests.swift: InitialSyncTests.</summary>
public sealed class InitialSyncTests
{
    [Fact]
    public async Task The_first_sync_downloads_one_page_of_the_inbox_and_remembers_the_history_id()
    {
        await using var env = await SyncEnv.CreateAsync();
        env.Seed(120);
        Assert.True(await env.Sync.SyncNowAsync());
        Assert.Equal(50, (await env.InboxAsync()).Count);
        var state = await env.Store.GetSyncStateAsync(env.Id);
        Assert.NotNull(state?.HistoryId);
        Assert.Contains(await env.Store.GetLabelsAsync(env.Id), label => label.Id == "Label_1" && label.Kind == LabelKind.User);
        var page = await env.Store.GetMailboxPageAsync(env.Id, "INBOX");
        Assert.NotNull(page?.NextPageToken);
    }

    [Fact]
    public async Task Load_more_fetches_the_next_pages_until_the_mailbox_ends()
    {
        await using var env = await SyncEnv.CreateAsync();
        env.Seed(120);
        await env.Sync.SyncNowAsync();
        var second = await env.Sync.LoadMoreAsync("INBOX");
        Assert.True(second.ThreadIds.Count == 50 && second.HasMore);
        var third = await env.Sync.LoadMoreAsync("INBOX");
        Assert.True(third.ThreadIds.Count == 20 && !third.HasMore);
        Assert.Equal(120, (await env.InboxAsync()).Count);
        var calls = env.Gmail.With(s => s.ThreadListCalls);
        var done = await env.Sync.LoadMoreAsync("INBOX");
        Assert.True(done.ThreadIds.Count == 0 && !done.HasMore);
        Assert.Equal(calls, env.Gmail.With(s => s.ThreadListCalls));
    }

    [Fact]
    public async Task A_mailbox_never_opened_loads_its_first_page_on_demand()
    {
        await using var env = await SyncEnv.CreateAsync();
        env.Seed(3);
        env.Gmail.AddMessage("s1", labels: ["SENT"]);
        await env.Sync.SyncNowAsync();
        Assert.Null(await env.Store.GetThreadAsync(env.Id, "s1"));
        var page = await env.Sync.LoadMoreAsync("SENT");
        Assert.True(page.ThreadIds.SequenceEqual(["s1"]) && !page.HasMore);
        Assert.NotNull(await env.Store.GetThreadAsync(env.Id, "s1"));
    }

    [Fact]
    public async Task Progress_reports_done_of_total_and_every_event_carries_the_account()
    {
        await using var env = await SyncEnv.CreateAsync();
        env.Seed(12);
        await env.Sync.SyncNowAsync();
        Assert.True(await env.Log.WaitAsync(events => EventLog.Has(events, new SyncEventKind.Progress(12, 12))));
        Assert.NotEmpty(await env.Log.EventsAsync());
        Assert.Equal([env.Id], await env.Log.AccountIdsAsync());
        var statuses = await env.Log.StatusesAsync();
        Assert.Equal(new AccountSyncStatus.Syncing(), statuses[0]);
        Assert.Equal(new AccountSyncStatus.Idle(env.Clock.Now), statuses[^1]);
    }

    [Fact]
    public async Task Contacts_and_labels_arrive_in_the_same_round()
    {
        await using var env = await SyncEnv.CreateAsync();
        env.Seed(1);
        await env.Sync.SyncNowAsync();
        var hits = await env.Store.GetSuggestionsAsync(env.Id, "dana");
        Assert.Contains("dana@example.test", hits.Select(hit => hit.Email));
        Assert.Equal("sync-1", await env.Store.GetContactSyncTokenAsync(env.Id, ContactSource.Contacts));
        Assert.True(await env.Log.WaitAsync(events => EventLog.HasKind<SyncEventKind.ContactsChanged>(events)));
    }

    [Fact]
    public async Task A_people_failure_does_not_fail_the_cycle()
    {
        await using var env = await SyncEnv.CreateAsync();
        env.Seed(2);
        env.Gmail.With(s => s.PeopleStatus = 403);
        Assert.True(await env.Sync.SyncNowAsync());
        Assert.Equal(2, (await env.InboxAsync()).Count);
    }

    [Fact]
    public async Task An_idle_cycle_downloads_nothing()
    {
        await using var env = await SyncEnv.CreateAsync();
        env.Seed(5);
        await env.Sync.SyncNowAsync();
        var gets = env.Gmail.With(s => s.ThreadGetCalls);
        Assert.True(await env.Sync.SyncNowAsync());
        Assert.Equal(gets, env.Gmail.With(s => s.ThreadGetCalls));
    }
}

/// <summary>Ports SyncTests.swift: IncrementalSyncTests.</summary>
public sealed class IncrementalSyncTests
{
    [Fact]
    public async Task A_new_message_arrives_through_history_and_is_announced()
    {
        await using var env = await SyncEnv.CreateAsync();
        env.Seed(3);
        await env.Sync.SyncNowAsync();
        var before = (await env.Store.GetSyncStateAsync(env.Id))!.HistoryId!.Value;
        env.Gmail.AddMessage("fresh", "m-fresh", subject: "Lunch plans", from: "erin@example.test");
        await env.Sync.SyncNowAsync();
        Assert.NotNull(await env.Store.GetThreadAsync(env.Id, "fresh"));
        var after = (await env.Store.GetSyncStateAsync(env.Id))!.HistoryId!.Value;
        Assert.True(after > before);
        Assert.True(await env.Log.WaitAsync(events => EventLog.HasKind<SyncEventKind.NewMessages>(events)));
        var announced = await env.Log.NewMessagesAsync();
        Assert.Equal(["m-fresh"], announced.Select(message => message.MessageId));
        Assert.Equal("erin@example.test", announced[0].SenderEmail);
    }

    [Fact]
    public async Task The_first_sync_does_not_announce_existing_mail()
    {
        await using var env = await SyncEnv.CreateAsync();
        env.Seed(4);
        await env.Sync.SyncNowAsync();
        Assert.Empty(await env.Log.NewMessagesAsync());
    }

    [Fact]
    public async Task A_read_in_another_client_updates_the_local_labels()
    {
        await using var env = await SyncEnv.CreateAsync();
        env.Seed(2);
        await env.Sync.SyncNowAsync();
        env.Gmail.ChangeLabels("m-t0", remove: ["UNREAD"]);
        await env.Sync.SyncNowAsync();
        Assert.DoesNotContain("UNREAD", await env.LabelsOfAsync("m-t0"));
        Assert.Contains("UNREAD", await env.LabelsOfAsync("m-t1"));
        Assert.Contains("t0", await env.Log.ChangedThreadsAsync());
    }

    [Fact]
    public async Task A_deletion_removes_the_message_and_its_thread()
    {
        await using var env = await SyncEnv.CreateAsync();
        env.Seed(2);
        await env.Sync.SyncNowAsync();
        env.Gmail.DeleteMessage("m-t1");
        await env.Sync.SyncNowAsync();
        Assert.Null(await env.Store.GetThreadAsync(env.Id, "t1"));
        Assert.NotNull(await env.Store.GetThreadAsync(env.Id, "t0"));
    }

    [Fact]
    public async Task A_reply_refreshes_the_whole_thread()
    {
        await using var env = await SyncEnv.CreateAsync();
        env.Seed(1);
        await env.Sync.SyncNowAsync();
        env.Gmail.AddMessage("t0", "m-reply", from: "erin@example.test");
        await env.Sync.SyncNowAsync();
        Assert.Equal(2, (await env.Store.GetMessageIdsAsync(env.Id, "t0")).Count);
    }

    [Fact]
    public async Task An_expired_history_resyncs_the_visible_mailboxes()
    {
        await using var env = await SyncEnv.CreateAsync();
        env.Seed(4);
        await env.Sync.SyncNowAsync();

        // Archived elsewhere with no history record, and a new thread, while the id has expired.
        env.Gmail.SilentlyChangeLabels("m-t1", remove: ["INBOX"]);
        env.Gmail.AddMessage("late", "m-late");
        env.Gmail.With(s => s.HistoryExpired = true);
        Assert.True(await env.Sync.SyncNowAsync());
        var ids = (await env.InboxAsync()).Select(thread => thread.Id).ToHashSet();
        Assert.True(ids.SetEquals(["t0", "t2", "t3", "late"]));
        var state = (await env.Store.GetSyncStateAsync(env.Id))!.HistoryId!.Value;
        Assert.True(state >= 1_000);
        env.Gmail.With(s => s.HistoryExpired = false);
        var calls = env.Gmail.With(s => s.HistoryCalls);
        await env.Sync.SyncNowAsync();
        Assert.Equal(calls + 1, env.Gmail.With(s => s.HistoryCalls));
    }

    [Fact]
    public async Task A_resync_only_touches_mailboxes_the_user_opened()
    {
        await using var env = await SyncEnv.CreateAsync();
        env.Seed(2);
        env.Gmail.AddMessage("s1", labels: ["SENT"]);
        await env.Sync.SyncNowAsync();
        env.Gmail.With(s => s.HistoryExpired = true);
        await env.Sync.SyncNowAsync();
        Assert.Null(await env.Store.GetThreadAsync(env.Id, "s1"));
    }
}
