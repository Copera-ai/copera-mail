using GNative.Core.Gmail;
using GNative.Core.Model;
using GNative.Core.Sync;

namespace GNative.Core.Tests.Sync;

/// <summary>Ports PrefetchTests.swift: new mail is read in full at once; the rest of the mailbox is read in the background, unread first.</summary>
public sealed class PrefetchTests
{
    private static SyncConfig Quick(SyncConfig config) => config with
    {
        Prefetch = config.Prefetch with
        {
            QuietPeriod = TimeSpan.Zero,
            PollInterval = TimeSpan.FromSeconds(0.01),
            BatchSize = 3,
            Concurrency = 1,
            Backoff = TimeSpan.FromSeconds(0.01),
            MaxBackoff = TimeSpan.FromSeconds(0.05),
        },
    };

    private static List<string> FullRequests(SyncEnv env) =>
        [.. env.Gmail.Requests
            .Where(request => request.Path.Contains("/threads/", StringComparison.Ordinal) && request.Query.Contains("format=full", StringComparison.Ordinal))
            .Select(request => request.Path[(request.Path.LastIndexOf('/') + 1)..])];

    private static async Task<bool> HasBodyAsync(SyncEnv env, string thread) => await env.Store.GetBodyAsync(env.Id, "m-" + thread, BodyFormat.Full) is not null;

    [Fact]
    public async Task Prefetch_reads_unread_inbox_first_then_the_rest_then_other_mailboxes_and_skips_the_bin()
    {
        await using var env = await SyncEnv.CreateAsync(configure: Quick);
        env.Gmail.AddMessage("r-old", "m-r-old", ["INBOX"], ageSeconds: 2_000);
        env.Gmail.AddMessage("u-old", "m-u-old", ["INBOX", "UNREAD"], ageSeconds: 1_000);
        env.Gmail.AddMessage("r-new", "m-r-new", ["INBOX"], ageSeconds: 10);
        env.Gmail.AddMessage("u-new", "m-u-new", ["INBOX", "UNREAD"], ageSeconds: 500);
        env.Gmail.AddMessage("other", "m-other", ["STARRED"], ageSeconds: 0);
        env.Gmail.AddMessage("bin", "m-bin", ["TRASH"], ageSeconds: 0);
        await env.Sync.SyncNowAsync();
        await env.Sync.DownloadAsync(["other", "bin"], false, CancellationToken.None);
        Assert.Empty(FullRequests(env));
        await env.Sync.PrefetchToCompletionAsync();
        Assert.Equal(["u-new", "u-old", "r-new", "r-old", "other"], FullRequests(env));
        foreach (var thread in new[] { "u-new", "u-old", "r-new", "r-old", "other" })
        {
            Assert.True(await HasBodyAsync(env, thread), thread);
        }

        Assert.False(await HasBodyAsync(env, "bin"));
        Assert.Superset(new HashSet<string> { "u-new", "r-old", "other" }, await env.Log.ChangedThreadsAsync());
    }

    [Fact]
    public async Task A_second_run_finds_nothing_to_download()
    {
        await using var env = await SyncEnv.CreateAsync(configure: Quick);
        env.Seed(5);
        await env.Sync.SyncNowAsync();
        await env.Sync.PrefetchToCompletionAsync();
        var first = FullRequests(env).Count;
        Assert.Equal(5, first);
        await env.Sync.PrefetchToCompletionAsync();
        Assert.Equal(first, FullRequests(env).Count);
        Assert.Empty(await env.Store.GetThreadsMissingBodiesAsync(env.Id, 10));
    }

    [Fact]
    public async Task A_relaunch_resumes_with_what_is_still_missing()
    {
        await using var env = await SyncEnv.CreateAsync(configure: config => Quick(config) with { Prefetch = Quick(config).Prefetch with { CacheLimitBytes = 1 } });
        env.Seed(7);
        await env.Sync.SyncNowAsync();
        await env.Sync.PrefetchToCompletionAsync();
        Assert.Equal(3, FullRequests(env).Count);
        await using var relaunched = await SyncEnv.CreateAsync(id: "acc-a", store: env.Store, configure: Quick);
        relaunched.Gmail.With(s => s.Messages = env.Gmail.With(other => other.Messages));
        await relaunched.Sync.PrefetchToCompletionAsync();
        Assert.Equal(["t3", "t4", "t5", "t6"], FullRequests(relaunched));
    }

    [Fact]
    public async Task It_stays_quiet_while_the_user_scrolls_and_goes_on_afterwards()
    {
        await using var env = await SyncEnv.CreateAsync(configure: config => Quick(config) with { Prefetch = Quick(config).Prefetch with { QuietPeriod = TimeSpan.FromSeconds(5) } });
        env.Seed(3);
        await env.Sync.SyncNowAsync();
        env.Sync.NoteUserActivity();
        env.Sync.StartPrefetch();
        await Task.Delay(250);
        Assert.Empty(FullRequests(env));
        env.Clock.Advance(6);
        await env.Sync.PrefetchToCompletionAsync();
        Assert.Equal(3, FullRequests(env).Count);
    }

    [Fact]
    public async Task The_setting_and_the_battery_each_stop_it()
    {
        await using var off = await SyncEnv.CreateAsync(configure: config => Quick(config) with { Prefetch = Quick(config).Prefetch with { IsEnabled = static () => false } });
        off.Seed(3);
        await off.Sync.SyncNowAsync();
        await off.Sync.PrefetchToCompletionAsync();
        Assert.Empty(FullRequests(off));
        await using var lowPower = await SyncEnv.CreateAsync(configure: config => Quick(config) with { Prefetch = Quick(config).Prefetch with { EnvironmentAllows = static () => false } });
        lowPower.Seed(3);
        await lowPower.Sync.SyncNowAsync();
        await lowPower.Sync.PrefetchToCompletionAsync();
        Assert.Empty(FullRequests(lowPower));
    }

    [Fact]
    public async Task A_rate_limit_sends_the_prefetch_away_for_minutes()
    {
        await using var env = await SyncEnv.CreateAsync(configure: Quick);
        env.Seed(3);
        await env.Sync.SyncNowAsync();
        env.Gmail.FailNext("/threads/t0", 429);
        env.Sync.StartPrefetch();
        for (var index = 0; index < 200 && FullRequests(env).Count == 0; index++)
        {
            await Task.Delay(10);
        }

        Assert.Single(FullRequests(env));
        for (var index = 0; index < 200 && env.Sync.Client.BackgroundPauseRemaining == 0; index++)
        {
            await Task.Delay(10);
        }

        Assert.True(env.Sync.Client.BackgroundPauseRemaining > 200);
        await Task.Delay(300);
        Assert.Single(FullRequests(env));
        Assert.Empty(env.Sync.PrefetchSkipped);
        foreach (var thread in new[] { "t0", "t1", "t2" })
        {
            Assert.False(await HasBodyAsync(env, thread));
        }

        await env.Sync.StopAsync();
    }

    [Fact]
    public async Task A_thread_that_vanished_is_skipped_not_retried_forever()
    {
        await using var env = await SyncEnv.CreateAsync(configure: Quick);
        env.Seed(2);
        await env.Sync.SyncNowAsync();
        env.Gmail.DeleteMessage("m-t0");
        await env.Sync.PrefetchToCompletionAsync();
        Assert.Single(FullRequests(env), "t0");
        Assert.True(await HasBodyAsync(env, "t1"));
    }

    [Fact]
    public async Task New_mail_is_fetched_in_full_before_it_is_announced()
    {
        await using var env = await SyncEnv.CreateAsync(configure: Quick);
        env.Seed(3);
        await env.Sync.SyncNowAsync();
        Assert.Empty(FullRequests(env));
        env.Gmail.AddMessage("fresh", "m-fresh", subject: "Lunch plans", from: "erin@example.test");
        await env.Sync.SyncNowAsync();
        Assert.Equal(["fresh"], FullRequests(env));
        Assert.True(await HasBodyAsync(env, "fresh"));
        Assert.True(await env.Log.WaitAsync(events => EventLog.HasKind<SyncEventKind.NewMessages>(events)));
        Assert.Equal(["m-fresh"], (await env.Log.NewMessagesAsync()).Select(message => message.MessageId));
        Assert.Equal(3, (await env.Store.GetThreadsMissingBodiesAsync(env.Id, 10)).Count);
    }

    [Fact]
    public async Task A_big_catch_up_is_left_to_the_metadata_pass_and_the_prefetch()
    {
        await using var env = await SyncEnv.CreateAsync(configure: config => Quick(config) with { Prefetch = Quick(config).Prefetch with { NewMailFullLimit = 2 } });
        env.Seed(1);
        await env.Sync.SyncNowAsync();
        for (var index = 0; index < 3; index++)
        {
            env.Gmail.AddMessage($"n{index}", $"m-n{index}");
        }

        await env.Sync.SyncNowAsync();
        Assert.Empty(FullRequests(env));
        Assert.NotNull(await env.Store.GetThreadAsync(env.Id, "n2"));
    }
}
